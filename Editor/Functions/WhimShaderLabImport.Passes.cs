using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine.Rendering;
using Lab = DCFApixels.WhimShader.Vendor.UnityShaderParser.ShaderLab;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderLabImport
    {
        sealed class ProgramPass
        {
            internal Lab.ShaderCodePassNode pass;
            internal int rank, index;
            internal string name, mode;
            internal WhimCustomPass custom;
            internal WhimImportedStates states;
            internal Dictionary<BlockNode, SlotReference> outputs = new();
            internal readonly List<VariantGroup> groups = new();
            internal string description => $"Pass {index} {name} ({mode ?? "untagged"})";
            internal string Prefix => custom == null ? "WSI_" : $"WSI_P{index}_";
            internal string Title => custom == null ? "" : custom.name + " · ";
        }

        ProgramPass current;

        // A switch selects the complete output after the two entry points have
        // been bound. Helpers, varying names and input structs are pass-local.
        void WirePasses(List<ProgramPass> programs)
        {
            SlotReference? noClip = null;
            foreach (var block in programs.SelectMany(p => p.outputs.Keys).Distinct())
            {
                SlotReference Value(ProgramPass pass)
                {
                    if (pass.outputs.TryGetValue(block, out var source)) return source;
                    if (block.descriptor != BlockFields.SurfaceDescription.AlphaClipThreshold)
                        throw new FormatException(pass.description + " has no " + block.name);
                    // Alpha clipping is a graph-wide setting. A pass without
                    // clip must accept zero and negative alpha as well.
                    if (!noClip.HasValue)
                    {
                        var constant = new Vector1Node();
                        constant.FindInputSlot<Vector1MaterialSlot>(Vector1Node.InputSlotXId).value = -65504;
                        graph.AddNode(constant);
                        noClip = constant.GetSlotReference(Vector1Node.OutputSlotId);
                    }
                    return noClip.Value;
                }

                var fallback = Value(programs[0]);
                var target = block.GetSlotReference(0);
                WhimShaderPassSwitchNode route = null;
                foreach (var program in programs.Skip(1))
                {
                    var source = Value(program);
                    if (source.Equals(fallback)) continue;
                    if (route == null)
                    {
                        route = new WhimShaderPassSwitchNode();
                        graph.AddNode(route);
                        Link(fallback, route.GetSlotReference(WhimShaderPassSwitchNode.Default));
                    }
                    var row = route.AddPass(program.custom);
                    Link(source, route.GetSlotReference(row.id));
                }
                Link(route == null ? fallback : route.GetSlotReference(WhimShaderPassSwitchNode.Output), target);
                if (route != null) report.converted.Add("Pass Switch · " + block.descriptor.displayName);
            }
        }

        void ImportSettings(Lab.SubShaderNode sub, ProgramPass program, HashSet<string> explicitTags)
        {
            var passes = WhimCustomPass.Target(graph).customPasses;
            var pass = program.custom = WhimCustomPass.Add(passes);
            pass.importedStates = program.states;
            string label = program.name ?? program.mode ?? "Pass " + program.index;
            if (WhimCustomPass.Error(passes, pass, label, false) == null) pass.name = label;
            else report.review.Add(program.description + " renamed to " + pass.name);
            if (program.rank == 0)
            {
                string error = WhimCustomPass.Error(passes, pass, program.mode, true);
                if (error != null) throw new FormatException(error);
                pass.lightMode = program.mode;
            }
            else
            {
                pass.Rename(passes, pass.name);
                // Keep tags requested by later Renderer Features available even
                // when an earlier untagged pass has exactly the same name.
                string stem = pass.lightMode;
                for (int suffix = 2; explicitTags.Contains(pass.lightMode) ||
                    WhimCustomPass.Error(passes, pass, pass.lightMode, true) != null; ++suffix)
                    pass.lightMode = stem + suffix;
                report.review.Add($"{program.description} assigned a new LightMode {pass.lightMode}.");
            }
            pass.followName = false;
            pass.zWrite = WhimCustomPass.WriteDepth.On;
            foreach (var command in sub.Commands.Concat(program.pass.Commands))
            {
                switch (command)
                {
                    case Lab.ShaderLabCommandNameNode or Lab.ShaderLabCommandLodNode: break;
                    case Lab.ShaderLabCommandTagsNode tags:
                        foreach (var tag in tags.Tags)
                        {
                            if (tag.Key == "RenderPipeline" && tag.Value != "UniversalPipeline")
                                throw new FormatException("Only URP or untagged passes are supported.");
                            if (tag.Key is not ("LightMode" or "RenderPipeline"))
                                report.review.Add($"{pass.name} · Check tag {tag.Key} = {tag.Value}");
                        }
                        break;
                    case Lab.ShaderLabCommandLightingNode l when !l.Enabled.IsPropertyReference && !l.Enabled.Value: break;
                    case Lab.ShaderLabCommandCullNode c when !c.Mode.IsPropertyReference:
                        pass.faces = c.Mode.Value switch
                        {
                            Lab.CullMode.Off => WhimCustomPass.Faces.Both,
                            Lab.CullMode.Front => WhimCustomPass.Faces.Back, _ => WhimCustomPass.Faces.Front
                        };
                        break;
                    case Lab.ShaderLabCommandZWriteNode w when !w.Enabled.IsPropertyReference:
                        pass.zWrite = w.Enabled.Value ? WhimCustomPass.WriteDepth.On : WhimCustomPass.WriteDepth.Off;
                        break;
                    case Lab.ShaderLabCommandZTestNode z when !z.Mode.IsPropertyReference:
                        pass.zTest = Comparison(z.Mode.Value);
                        break;
                    case Lab.ShaderLabCommandColorMaskNode c when !c.Mask.IsPropertyReference && c.RenderTarget == 0:
                        pass.colorMask = WhimCustomPass.Channels.None;
                        if (!c.IsZeroMask)
                            foreach (char channel in c.Mask.Value.ToUpperInvariant())
                                pass.colorMask |= channel switch
                                {
                                    'R' => WhimCustomPass.Channels.R, 'G' => WhimCustomPass.Channels.G,
                                    'B' => WhimCustomPass.Channels.B, 'A' => WhimCustomPass.Channels.A,
                                    _ => throw new FormatException("Unsupported ColorMask " + c.Mask)
                                };
                        break;
                    case Lab.ShaderLabCommandBlendNode b:
                        try { pass.blend = CustomBlend(b); }
                        catch (FormatException) when (!string.IsNullOrEmpty(pass.importedStates.blend))
                        { report.review.Add(pass.name + " uses exact imported blend factors."); }
                        break;
                    case Lab.ShaderLabCommandAlphaToMaskNode: break;
                    case Lab.ShaderLabCommandStencilNode s:
                        Stencil(pass, s);
                        break;
                    default: throw new FormatException("Unsupported or property-driven state " +
                        command.GetType().Name.Replace("ShaderLabCommand", "").Replace("Node", ""));
                }
            }
            report.converted.Add($"{program.description} → {pass.name} · {pass.lightMode} · {pass.faces} faces · {pass.blend} · ZWrite {pass.zWrite} · ZTest {pass.zTest} · {pass.colorMask}");
            report.review.Add($"Request {pass.lightMode} with a Renderer Feature to draw {pass.name} in URP.");
        }

        static WhimCustomPass.Comparison Comparison(Lab.ComparisonMode value) =>
            value == Lab.ComparisonMode.Off ? WhimCustomPass.Comparison.Always :
            (WhimCustomPass.Comparison)Enum.Parse(typeof(WhimCustomPass.Comparison), value.ToString());

        static WhimCustomPass.Blending CustomBlend(Lab.ShaderLabCommandBlendNode b)
        {
            if (b.RenderTarget != 0 || b.SourceFactorRGB?.IsPropertyReference == true ||
                b.DestinationFactorRGB?.IsPropertyReference == true || b.SourceFactorAlpha?.IsPropertyReference == true ||
                b.DestinationFactorAlpha?.IsPropertyReference == true)
                throw new FormatException("Per-target or property-driven Blend requires manual conversion.");
            string rgb = b.Enabled ? $"{b.SourceFactorRGB} {b.DestinationFactorRGB}" : "Off";
            string alpha = b.SourceFactorAlpha.HasValue ? $"{b.SourceFactorAlpha} {b.DestinationFactorAlpha}" : rgb;
            if (rgb == "SrcAlpha OneMinusSrcAlpha" && alpha == "One OneMinusSrcAlpha") return WhimCustomPass.Blending.Alpha;
            if (alpha != rgb) throw new FormatException("Unsupported separate alpha blend factors.");
            return rgb switch
            {
                "Off" or "One Zero" => WhimCustomPass.Blending.Disabled,
                "SrcAlpha OneMinusSrcAlpha" => WhimCustomPass.Blending.StraightAlpha,
                "One OneMinusSrcAlpha" => WhimCustomPass.Blending.PremultipliedInput,
                "SrcAlpha One" => WhimCustomPass.Blending.Additive,
                "One One" => WhimCustomPass.Blending.Add,
                "DstColor Zero" => WhimCustomPass.Blending.Multiply,
                _ => throw new FormatException("Unsupported Blend " + rgb)
            };
        }

        static void Stencil(WhimCustomPass p, Lab.ShaderLabCommandStencilNode s)
        {
            static T Literal<T>(Lab.PropertyReferenceOr<T> v) => v.IsPropertyReference ?
                throw new FormatException("Property-driven Stencil requires manual conversion.") : v.Value;
            if (!s.ComparisonOperationFront.Equals(s.ComparisonOperationBack) ||
                !s.PassOperationFront.Equals(s.PassOperationBack) || !s.FailOperationFront.Equals(s.FailOperationBack) ||
                !s.ZFailOperationFront.Equals(s.ZFailOperationBack))
                throw new FormatException("Two-sided Stencil requires manual conversion.");
            static StencilOp Operation(Lab.StencilOp op) => op switch
            {
                Lab.StencilOp.IncrSat => StencilOp.IncrementSaturate,
                Lab.StencilOp.DecrSat => StencilOp.DecrementSaturate,
                Lab.StencilOp.IncrWrap => StencilOp.IncrementWrap,
                Lab.StencilOp.DecrWrap => StencilOp.DecrementWrap,
                _ => (StencilOp)Enum.Parse(typeof(StencilOp), op.ToString())
            };
            p.stencil = true;
            p.reference = Literal(s.Ref);
            p.readMask = Literal(s.ReadMask);
            p.writeMask = Literal(s.WriteMask);
            p.compare = Comparison(Literal(s.ComparisonOperation));
            p.pass = Operation(Literal(s.PassOperation));
            p.fail = Operation(Literal(s.FailOperation));
            p.zFail = Operation(Literal(s.ZFailOperation));
        }
    }
}
