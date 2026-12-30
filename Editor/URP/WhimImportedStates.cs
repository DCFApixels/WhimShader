using System;
using System.Text.RegularExpressions;
using UnityEditor.ShaderGraph;

namespace DCFApixels.WhimShader
{
    // An empty field delegates to the ordinary Whim Surface / custom pass state.
    // Do not mutate shared URP descriptors or pass templates.
    [Serializable]
    internal struct WhimImportedStates
    {
        public string cull, zWrite, zTest, blend, alphaToMask;
        internal bool Any => !string.IsNullOrEmpty(cull + zWrite + zTest + blend + alphaToMask);

        internal RenderStateCollection Apply(RenderStateCollection input)
        {
            if (!Any) return input;
            var output = new RenderStateCollection();
            foreach (var item in input)
            {
                string replacement = item.descriptor.type switch
                {
                    RenderStateType.Cull => cull, RenderStateType.ZWrite => zWrite,
                    RenderStateType.ZTest => zTest, RenderStateType.Blend => blend,
                    RenderStateType.AlphaToMask => alphaToMask, _ => null
                };
                if (string.IsNullOrEmpty(replacement)) output.Add(item.descriptor, item.fieldConditions);
            }
            // MultiJson is editable. Accept identifiers and property references only.
            const string token = @"(?:[a-zA-Z_]\w*|\[[a-zA-Z_]\w*\])";
            void Add(RenderStateType type, string value)
            {
                if (string.IsNullOrEmpty(value)) return;
                string pattern = type == RenderStateType.Blend ? token + " " + token + "(?:, " + token + " " + token + ")?" : token;
                if (!Regex.IsMatch(value, @"\A" + pattern + @"\z"))
                    throw new InvalidOperationException("Invalid imported " + type + " state.");
                output.Add(new RenderStateDescriptor { type = type, value = type + " " + value });
            }
            Add(RenderStateType.Cull, cull);
            Add(RenderStateType.ZWrite, zWrite);
            Add(RenderStateType.ZTest, zTest);
            Add(RenderStateType.Blend, blend);
            Add(RenderStateType.AlphaToMask, alphaToMask);
            return output;
        }
    }
}
