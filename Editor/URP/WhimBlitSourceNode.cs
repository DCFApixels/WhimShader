using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing.Controls;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    [Title("Input", "Universal", "Blit UV")]
    [SubTargetFilter(typeof(UniversalFullscreenSubTarget))]
    internal sealed class WhimBlitUVNode : AbstractMaterialNode, IGeneratesBodyCode, IGeneratesFunction, IMayRequireMeshUV
    {
        public WhimBlitUVNode() { name = "Blit UV"; UpdateNodeAfterDeserialization(); }
        public override void UpdateNodeAfterDeserialization()
        {
            AddSlot(new Vector2MaterialSlot(0, "UV", "UV", SlotType.Output, Vector2.zero, ShaderStageCapability.Fragment));
            AddSlot(new Vector4MaterialSlot(1, "Texel Size", "TexelSize", SlotType.Output, Vector4.zero, ShaderStageCapability.Fragment));
        }
        public bool RequiresMeshUV(UVChannel channel, ShaderStageCapability stageCapability = ShaderStageCapability.All) =>
            channel == UVChannel.UV0;
        public void GenerateNodeFunction(FunctionRegistry registry, GenerationMode mode) => WhimBlitSourceNode.Register(registry, mode);
        public void GenerateNodeCode(ShaderStringBuilder sb, GenerationMode mode)
        {
            sb.AppendLine($"float2 {GetVariableNameForSlot(0)} = WhimBlitUV(IN.uv0.xy);");
            sb.AppendLine($"float4 {GetVariableNameForSlot(1)} = _BlitTexture_TexelSize;");
        }
    }

    // Blit.hlsl also declares its own Attributes, Varyings and Vert. Share URP's
    // texture declaration with native Sample Buffer nodes instead of including it.
    [Title("Input", "Universal", "Blit Source")]
    [SubTargetFilter(typeof(UniversalFullscreenSubTarget))]
    internal sealed class WhimBlitSourceNode : AbstractMaterialNode, IGeneratesBodyCode, IGeneratesFunction, IMayRequireMeshUV
    {
        internal const int UV = 0, RGBA = 1, Alpha = 2;
        const ShaderStageCapability Fragment = ShaderStageCapability.Fragment;
        internal enum Filter { Linear, Point }
        [SerializeField] Filter sampling;
        [EnumControl("Filter")]
        public Filter filter
        {
            get => sampling;
            set { if (sampling != value) { sampling = value; Dirty(ModificationScope.Graph); } }
        }
        public override bool hasPreview => true;
        public override PreviewMode previewMode => PreviewMode.Preview2D;

        public WhimBlitSourceNode()
        {
            name = "Blit Source";
            synonyms = new[] { "camera color", "fullscreen", "blit texture" };
            UpdateNodeAfterDeserialization();
        }

        public override void UpdateNodeAfterDeserialization()
        {
            AddSlot(new UVMaterialSlot(UV, "UV", "UV", UVChannel.UV0, Fragment));
            AddSlot(new Vector4MaterialSlot(RGBA, "RGBA", "RGBA", SlotType.Output, Vector4.zero, Fragment));
            AddSlot(new Vector1MaterialSlot(Alpha, "A", "A", SlotType.Output, 1, Fragment));
        }

        public bool RequiresMeshUV(UVChannel channel, ShaderStageCapability stageCapability = ShaderStageCapability.All) =>
            channel == UVChannel.UV0 && !FindInputSlot<MaterialSlot>(UV).isConnected;

        public void GenerateNodeCode(ShaderStringBuilder sb, GenerationMode mode)
        {
            string uv = GetSlotValue(UV, mode);
            if (!FindInputSlot<MaterialSlot>(UV).isConnected) uv = $"WhimBlitUV({uv})";
            sb.AppendLine($"$precision4 {GetVariableNameForSlot(RGBA)} = WhimBlit{filter}({uv});");
            sb.AppendLine($"$precision {GetVariableNameForSlot(Alpha)} = {GetVariableNameForSlot(RGBA)}.a;");
        }

        public void GenerateNodeFunction(FunctionRegistry registry, GenerationMode mode) => Register(registry, mode);

        internal static bool UsesBlit(string body) => body != null &&
            (body.Contains("WhimBlitLinear") || body.Contains("WhimBlitPoint"));

        internal static void Register(FunctionRegistry registry, GenerationMode mode)
        {
            if (!mode.IsPreview())
                new UniversalSampleBufferNode { bufferType = UniversalSampleBufferNode.BufferType.BlitSource }
                    .GenerateNodeFunction(registry, mode);
            registry.ProvideFunction("WhimBlitUV", b =>
            {
                // Individual node previews compile with SG's generic preview
                // target, where URP's XR macros and global samplers are absent.
                if (mode.IsPreview())
                {
                    b.AppendLine("TEXTURE2D(_BlitTexture);");
                    b.AppendLine("SAMPLER(whim_linear_clamp_sampler);");
                    b.AppendLine("SAMPLER(whim_point_clamp_sampler);");
                }
                b.AppendLine("float4 _BlitScaleBias;");
                b.AppendLine("float4 _BlitTexture_TexelSize;");
                b.AppendLine("float2 WhimBlitUV(float2 uv) { return uv * _BlitScaleBias.xy + _BlitScaleBias.zw; }");
                string sample = mode.IsPreview() ? "SAMPLE_TEXTURE2D_LOD" : "SAMPLE_TEXTURE2D_X_LOD";
                void Sampling(string filter, string sampler)
                {
                    b.AppendLine($"float4 WhimBlit{filter}LOD(float2 uv, float lod) {{ return {sample}(_BlitTexture, {sampler}, uv, lod); }}");
                    b.AppendLine($"float4 WhimBlit{filter}(float2 uv) {{ return WhimBlit{filter}LOD(uv, 0); }}");
                }
                Sampling("Linear", mode.IsPreview() ? "whim_linear_clamp_sampler" : "sampler_LinearClamp");
                Sampling("Point", mode.IsPreview() ? "whim_point_clamp_sampler" : "sampler_PointClamp");
            });
        }
    }
}
