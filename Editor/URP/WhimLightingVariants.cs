using System;
using System.Linq;
using UnityEditor.ShaderGraph;

namespace DCFApixels.WhimShader
{
    // Only restrict families the ShaderLab importer understands. Other URP
    // keywords (including built-in pass and instancing requirements) stay native.
    [Serializable]
    internal struct WhimLightingVariants
    {
        public bool imported;
        public string[] enabled;

        internal static bool Supported(string word) =>
            word is "_MAIN_LIGHT_SHADOWS" or "_MAIN_LIGHT_SHADOWS_CASCADE" or "_MAIN_LIGHT_SHADOWS_SCREEN"
                or "_ADDITIONAL_LIGHTS" or "_ADDITIONAL_LIGHTS_VERTEX" or "_ADDITIONAL_LIGHT_SHADOWS"
                or "_SHADOWS_SOFT" or "_SHADOWS_SOFT_LOW" or "_SHADOWS_SOFT_MEDIUM" or "_SHADOWS_SOFT_HIGH"
                or "_SCREEN_SPACE_OCCLUSION" or "_CLUSTER_LIGHT_LOOP" or "_REFLECTION_PROBE_BLENDING"
                or "_REFLECTION_PROBE_BOX_PROJECTION" or "_REFLECTION_PROBE_ATLAS";

        internal KeywordCollection Apply(KeywordCollection keywords)
        {
            if (!imported) return keywords;
            var declarations = enabled ?? Array.Empty<string>();
            bool Keep(string name) => !Supported(name) || declarations.Contains(name);
            var result = new KeywordCollection();
            foreach (var item in keywords)
            {
                var keyword = item.descriptor;
                if (!Keep(keyword.referenceName)) continue;
                if (keyword.type == KeywordType.Enum && keyword.entries != null)
                {
                    // Each enum uses an empty prefix. Rebuild a filtered copy so
                    // another pass or graph cannot inherit this import's choices.
                    keyword.entries = keyword.entries.Where(entry => Keep(keyword.referenceName + "_" + entry.referenceName)).ToArray();
                    if (keyword.entries.Length < 2) continue;
                }
                result.Add(keyword, item.fieldConditions);
            }
            return result;
        }
    }
}
