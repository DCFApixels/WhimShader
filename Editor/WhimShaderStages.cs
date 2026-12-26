using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;

namespace DCFApixels.WhimShader
{
    static class WhimShaderStages
    {
        // SG 17.7 declares All here, but its raster implementation uses fwidth.
        internal static void Prepare(AbstractMaterialNode node)
        {
            if (node is RoundedPolygonNode)
                foreach (var slot in node.GetOutputSlots<MaterialSlot>())
                    slot.stageCapability = ShaderStageCapability.Fragment;
        }

        internal static void Prepare(GraphData graph)
        {
            WhimGeometryStack.Migrate(graph);
            WhimShaderNodePresentationMetadata.Prepare(graph);
            foreach (var node in graph.GetNodes<RoundedPolygonNode>()) Prepare(node);
        }

        internal static bool Compatible(MaterialSlot a, MaterialSlot b)
        {
            if (a == null || b == null || a.isInputSlot == b.isInputSlot) return false;
            if ((a is WhimGeometrySlot) != (b is WhimGeometrySlot)) return false;
            if (a is WhimGeometrySlot geometry) return geometry.HasExplicitCompatibility(b);
            var source = a.isOutputSlot ? a : b;
            var input = a.isInputSlot ? a : b;
            // Follow inputs of the producer and consumers of the destination only.
            // Sibling uses of the producer do not constrain this new branch.
            var available = source.owner?.owner == null ? source.stageCapability :
                NodeUtils.GetEffectiveShaderStageCapability(source, true);
            if (available == ShaderStageCapability.None) return false;
            if (available == ShaderStageCapability.All) return true;
            var required = input.owner?.owner == null ? input.stageCapability :
                NodeUtils.GetEffectiveShaderStageCapability(input, false);
            // None downstream means the value feeds both stages, requiring All upstream.
            return required == ShaderStageCapability.All || required == available;
        }
    }
}
