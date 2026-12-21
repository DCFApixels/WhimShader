// Sampling contract adapted from SampleTexture2DNode, Unity Shader Graph 17.7.
// Copyright Unity Technologies ApS. Unity Companion License, see ThirdPartyNotices.md.
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    // Keep SG's texture/UV controls, mip slots and stage restrictions. A plain
    // SAMPLE_TEXTURE2D call does not apply texture scale/offset or decode HDR.
    internal sealed class WhimShaderRawSampleNode : SampleTexture2DNode
    {
        [SerializeField] internal bool transformUV;
        internal override bool ExposeToSearcher => false;

        public WhimShaderRawSampleNode() { name = "Sample Texture 2D (Raw)"; }

        public override void GenerateNodeCode(ShaderStringBuilder sb, GenerationMode generationMode)
        {
            var texture = GetSlotValue(TextureInputId, generationMode);
            var sampler = FindInputSlot<MaterialSlot>(SamplerInput).isConnected
                ? GetSlotValue(SamplerInput, generationMode) : texture;
            string uv = GetSlotValue(UVInput, generationMode);
            if (transformUV) uv = $"{texture}.GetTransformedUV({uv})";
            string macro = MipSamplingModesUtils.Get2DTextureSamplingMacro(mipSamplingMode, !enableGlobalMipBias, false);
            string extra = MipSamplingModesUtils.GetSamplerMipArgs(this, mipSamplingMode, new Mip2DSamplingInputs
            {
                biasInput = MipBiasInput, lodInput = LodInput, ddxInput = DdxInput, ddyInput = DdyInput
            }, generationMode);
            string output = GetVariableNameForSlot(OutputSlotRGBAId);
            sb.AppendLine($"$precision4 {output} = {macro}({texture}.tex, {sampler}.samplerstate, {uv}{extra});");
            if (textureType == UnityEditor.ShaderGraph.TextureType.Normal)
            {
                string unpack = normalMapSpace == NormalMapSpace.Tangent ? "UnpackNormal" : "UnpackNormalRGB";
                sb.AppendLine($"{output}.rgb = {unpack}({output});");
            }
            for (int i = 0; i < 4; i++)
                sb.AppendLine($"$precision {GetVariableNameForSlot(OutputSlotRId + i)} = {output}.{"rgba"[i]};");
        }
    }
}
