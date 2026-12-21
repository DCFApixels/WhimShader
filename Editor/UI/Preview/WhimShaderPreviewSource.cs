using System;
using System.Text.RegularExpressions;
using UnityEditor.ShaderGraph;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    internal static class WhimShaderPreviewLighting
    {
        // Unity 17.7 PreviewManager uses this key light and a camera on -Z.
        // URP GetMainLight points towards the light. Shader Graph's native
        // Main Light Direction returns the opposite (the incident ray).
        internal static readonly Quaternion Rotation = Quaternion.Euler(50f, 50f, 0f);
        internal static readonly Vector3 ToLight = Rotation * Vector3.back;
        static readonly string Ray = FormattableString.Invariant($"float3({-ToLight.x:R}, {-ToLight.y:R}, {-ToLight.z:R})");

        // Only match the pinned native function's preview fallback. Never
        // substitute vector literals in user functions or in exported shaders.
        static readonly Regex NativeMainLight = new(
            @"(\bvoid\s+MainLightDirection_(?:half|float)\s*\(\s*out\s+(?:half|float)3\s+Direction\s*\)\s*" +
            @"\{\s*#if\s+SHADERGRAPH_PREVIEW\s+Direction\s*=\s*)half3\(-0\.5,\s*-0\.5,\s*0\)" +
            @"(?=;\s*#else\s+Direction\s*=\s*SHADERGRAPH_MAIN_LIGHT_DIRECTION\(\);)");

        internal static string Apply(string source) =>
            source != null && source.Contains("void MainLightDirection_")
                ? NativeMainLight.Replace(source, "$1" + Ray) : source;
    }

    /// <summary>Source adapter pinned to Shader Graph 17.7 GenerateSurfaceDescriptionRemap.</summary>
    internal static class WhimShaderPreviewSource
    {
        static readonly Regex Assignment = new(@"(?m)^[ \t]*surface\.Out[ \t]*=[^;\r\n]*;[ \t]*\r?$");
        const string ErrorColor = "float4(1.0f, 0.0f, 1.0f, 1.0f)";

        internal static bool Supports(MaterialSlot slot) => slot != null && slot.concreteValueType is
            ConcreteSlotValueType.Vector1 or ConcreteSlotValueType.Vector2 or ConcreteSlotValueType.Vector3 or
            ConcreteSlotValueType.Vector4 or ConcreteSlotValueType.Boolean;

        internal static string Prepare(string source, AbstractMaterialNode node, int? output)
        {
            source = WhimShaderPreviewLighting.Apply(source);
            return output.HasValue ? SelectOutput(source, node, output.Value) : source;
        }

        static string SelectOutput(string source, AbstractMaterialNode node, int slotId)
        {
            if (string.IsNullOrEmpty(source)) throw new InvalidOperationException("Native preview source is empty.");
            var slot = node.FindSlot<MaterialSlot>(slotId);
            if (!Supports(slot)) throw new InvalidOperationException("This output is not a numeric preview output.");
            var matches = Assignment.Matches(source);
            if (matches.Count != 1 || !matches[0].Value.Contains("all(isfinite(") || !matches[0].Value.Contains(ErrorColor))
                throw new InvalidOperationException("Shader Graph preview source no longer matches the pinned 17.7 output adapter.");

            // SubGraphOutput's ports are inputs. Its upstream expressions are emitted by native
            // generation even though the preview struct declares only the first output field.
            string raw = node.GetSlotValue(slotId, GenerationMode.Preview, node.concretePrecision);
            string adapted = node is SubGraphOutputNode
                ? GenerationUtils.AdaptNodeOutputForPreview(node, slotId, "(" + raw + ")")
                : GenerationUtils.AdaptNodeOutputForPreview(node, slotId);
            // Native 17.7 intentionally sets vector4 preview alpha to 1. Preserve its fourth
            // component here; the camera rerender alone cannot recover the discarded channel.
            if (slot.concreteValueType == ConcreteSlotValueType.Vector4) adapted = "float4(" + raw + ")";
            if (!node.isActive) adapted = "float4(0.0f, 0.0f, 0.0f, 0.0f)";
            string replacement = $"surface.Out = all(isfinite({raw})) ? {adapted} : {ErrorColor};";
            var match = matches[0];
            return source.Substring(0, match.Index) + replacement + source.Substring(match.Index + match.Length);
        }
    }
}
