using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace DCFApixels.WhimShader
{
    internal abstract class WhimLightingNode : AbstractMaterialNode, IGeneratesBodyCode,
        IGeneratesFunction, IMayRequireNormal, IMayRequirePosition, IMayRequireViewDirection,
        IMayRequirePixelPosition, IMayRequireMeshUV
    {
        protected const ShaderStageCapability Fragment = ShaderStageCapability.Fragment;
        protected abstract int NormalSlot { get; }
        public override bool hasPreview => true;
        public override PreviewMode previewMode => PreviewMode.Preview3D;
        public abstract void GenerateNodeCode(ShaderStringBuilder builder, GenerationMode generationMode);
        public void GenerateNodeFunction(FunctionRegistry registry, GenerationMode generationMode)
            => registry.RequiresIncludePath(WhimSurfaceSubTarget.ShaderRoot + "WhimLighting.hlsl");
        // Hide unused rows only in the canvas. Native hidden slots cannot be rewired
        // and can invalidate existing edges when a graph is opened again.
        internal static bool ShowPort(MaterialSlot slot) => slot.owner switch
        {
            UnityPBRNode pbr => pbr.Uses(slot.id) || slot.isConnected,
            SceneLightingNode scene => scene.Shows(slot.id) || slot.isConnected,
            _ => true
        };
        public virtual NeededCoordinateSpace RequiresNormal(ShaderStageCapability stageCapability = ShaderStageCapability.All)
            => (stageCapability & Fragment) != 0
                ? FindSlot<NormalMaterialSlot>(NormalSlot).RequiresNormal(stageCapability) : NeededCoordinateSpace.None;
        public NeededCoordinateSpace RequiresPosition(ShaderStageCapability stageCapability = ShaderStageCapability.All)
            => (stageCapability & Fragment) != 0 ? NeededCoordinateSpace.World : NeededCoordinateSpace.None;
        public NeededCoordinateSpace RequiresViewDirection(ShaderStageCapability stageCapability = ShaderStageCapability.All)
            => (stageCapability & Fragment) != 0 ? NeededCoordinateSpace.World : NeededCoordinateSpace.None;
        public bool RequiresPixelPosition(ShaderStageCapability stageCapability = ShaderStageCapability.All)
            => (stageCapability & Fragment) != 0;
        public bool RequiresMeshUV(UVChannel channel, ShaderStageCapability stageCapability = ShaderStageCapability.All)
            => (stageCapability & Fragment) != 0 && (channel == UVChannel.UV1 || channel == UVChannel.UV2);
    }

    [Title("Lighting", "Unity PBR")]
    [SRPFilter(typeof(UniversalRenderPipeline))]
    [SubTargetFilter(typeof(WhimSurfaceSubTarget))]
    internal sealed class UnityPBRNode : WhimLightingNode, IMayRequireTangent, IMayRequireBitangent
    {
        internal const int BaseColorSlot = 0, WorldNormalSlot = 1, MetallicSlot = 2,
            SmoothnessSlot = 3, OcclusionSlot = 4, EmissionSlot = 5, ColorSlot = 6,
            SpecularSlot = 7, CoatMaskSlot = 8, CoatSmoothnessSlot = 9;
        [SerializeField] internal bool specularWorkflow;
        [SerializeField] internal CoordinateSpace normalSpace = CoordinateSpace.World;
        [SerializeField] internal bool highlights = true;
        [SerializeField] internal bool reflections = true;
        [SerializeField] internal bool clearCoat;

        internal bool Uses(int id) => id switch
        {
            MetallicSlot => !specularWorkflow,
            SpecularSlot => specularWorkflow,
            CoatMaskSlot or CoatSmoothnessSlot => clearCoat,
            _ => true
        };

        internal void UpdateNormal()
        {
            if (FindSlot<NormalMaterialSlot>(WorldNormalSlot)?.space == normalSpace) return;
            AddSlot(new NormalMaterialSlot(WorldNormalSlot, $"Normal ({normalSpace})", "NormalWS", normalSpace, Fragment),
                attemptToModifyExistingInstance: false, copyExistingValue: false);
        }

        public override NeededCoordinateSpace RequiresNormal(ShaderStageCapability stageCapability = ShaderStageCapability.All)
            => (stageCapability & Fragment) != 0 &&
               (normalSpace == CoordinateSpace.Tangent || !FindSlot<NormalMaterialSlot>(NormalSlot).isConnected)
                ? NeededCoordinateSpace.World : NeededCoordinateSpace.None;
        public NeededCoordinateSpace RequiresTangent(ShaderStageCapability stageCapability = ShaderStageCapability.All)
            => (stageCapability & Fragment) != 0 && normalSpace == CoordinateSpace.Tangent &&
               FindSlot<NormalMaterialSlot>(NormalSlot).isConnected ? NeededCoordinateSpace.World : NeededCoordinateSpace.None;
        public NeededCoordinateSpace RequiresBitangent(ShaderStageCapability stageCapability = ShaderStageCapability.All)
            => RequiresTangent(stageCapability);
        protected override int NormalSlot => WorldNormalSlot;
        public UnityPBRNode() { name = "Unity PBR"; UpdateNodeAfterDeserialization(); }
        public override void UpdateNodeAfterDeserialization()
        {
            AddSlot(new ColorRGBMaterialSlot(BaseColorSlot, "Base Color", "BaseColor", SlotType.Input,
                Color.grey, ColorMode.Default, Fragment));
            UpdateNormal();
            AddSlot(new Vector1MaterialSlot(MetallicSlot, "Metallic", "Metallic", SlotType.Input, 0, Fragment));
            AddSlot(new ColorRGBMaterialSlot(SpecularSlot, "Specular", "Specular", SlotType.Input,
                new Color(.04f, .04f, .04f), ColorMode.Default, Fragment));
            AddSlot(new Vector1MaterialSlot(SmoothnessSlot, "Smoothness", "Smoothness", SlotType.Input, .5f, Fragment));
            AddSlot(new Vector1MaterialSlot(OcclusionSlot, "Occlusion", "Occlusion", SlotType.Input, 1, Fragment));
            AddSlot(new ColorRGBMaterialSlot(EmissionSlot, "Emission", "Emission", SlotType.Input,
                Color.black, ColorMode.HDR, Fragment));
            AddSlot(new Vector1MaterialSlot(CoatMaskSlot, "Coat Mask", "CoatMask", SlotType.Input, 1, Fragment));
            AddSlot(new Vector1MaterialSlot(CoatSmoothnessSlot, "Coat Smoothness", "CoatSmoothness", SlotType.Input, 1, Fragment));
            AddSlot(new Vector3MaterialSlot(ColorSlot, "Color", "Color", SlotType.Output, Vector3.zero, Fragment));
            var order = new System.Collections.Generic.List<int> { BaseColorSlot, WorldNormalSlot, MetallicSlot,
                SpecularSlot, SmoothnessSlot, OcclusionSlot, EmissionSlot, CoatMaskSlot, CoatSmoothnessSlot, ColorSlot };
            RemoveSlotsNameNotMatching(order);
            SetSlotOrder(order);
        }
        public override void GenerateNodeCode(ShaderStringBuilder builder, GenerationMode generationMode)
        {
            string V(int slot) => GetSlotValue(slot, generationMode);
            string normal = "IN.WorldSpaceNormal";
            if (FindSlot<NormalMaterialSlot>(NormalSlot).isConnected)
            {
                var raw = V(NormalSlot);
                normal = normalSpace switch
                {
                    CoordinateSpace.Tangent => $"TransformTangentToWorld({raw}, float3x3(IN.WorldSpaceTangent, IN.WorldSpaceBiTangent, IN.WorldSpaceNormal))",
                    CoordinateSpace.Object => $"TransformObjectToWorldNormal({raw})",
                    _ => raw
                };
            }
            string args = $"{V(BaseColorSlot)}, {normal}, {(specularWorkflow ? "0" : V(MetallicSlot))}, " +
                $"{V(SmoothnessSlot)}, {V(OcclusionSlot)}, {V(EmissionSlot)}, IN.WorldSpaceViewDirection";
            if (specularWorkflow || !highlights || !reflections || clearCoat)
            {
                string Flag(bool value) => value ? "true" : "false";
                args += $", {Flag(specularWorkflow)}, {(specularWorkflow ? V(SpecularSlot) : "float3(0,0,0)")}, " +
                    $"{Flag(highlights)}, {Flag(reflections)}, {(clearCoat ? V(CoatMaskSlot) : "0")}, " +
                    (clearCoat ? V(CoatSmoothnessSlot) : "1") + ", false";
            }
            builder.AppendLine($"$precision3 {GetVariableNameForSlot(ColorSlot)} = WhimUnityPBR({args});");
        }
    }

    [Title("Lighting", "Scene Lighting")]
    [SRPFilter(typeof(UniversalRenderPipeline))]
    [SubTargetFilter(typeof(WhimSurfaceSubTarget))]
    internal sealed class SceneLightingNode : WhimLightingNode
    {
        [System.Flags]
        internal enum Group { Main = 1, Additional = 2, Indirect = 4, ShadowMask = 8, AmbientOcclusion = 16 }
        [SerializeField] internal Group collapsedOutputs;
        internal bool Shows(int slot) => (collapsedOutputs & (slot switch
        {
            1 or 2 or 3 or 4 => Group.Main,
            5 or 7 => Group.Additional,
            6 => Group.Indirect,
            8 => Group.ShadowMask,
            9 or 10 => Group.AmbientOcclusion,
            _ => (Group)0
        })) == 0;
        protected override int NormalSlot => 0;
        static readonly string[] Names = { "Main Direction", "Main Color", "Main Distance Attenuation",
            "Main Shadow Attenuation", "Additional Diffuse", "Baked GI", "Vertex Lighting", "Shadow Mask",
            "Direct AO", "Indirect AO" };
        static readonly string[] Fields = { "mainDirection", "mainColor", "mainDistanceAttenuation",
            "mainShadowAttenuation", "additionalDiffuse", "bakedGI", "vertexLighting", "shadowMask",
            "directAO", "indirectAO" };
        static readonly int[] Widths = { 3, 3, 1, 1, 3, 3, 3, 4, 1, 1 };
        public SceneLightingNode() { name = "Scene Lighting"; UpdateNodeAfterDeserialization(); }
        public override void UpdateNodeAfterDeserialization()
        {
            AddSlot(new NormalMaterialSlot(0, "Normal (World)", "NormalWS", CoordinateSpace.World, Fragment));
            for (int i = 0; i < Names.Length; i++)
            {
                int id = i + 1;
                if (Widths[i] == 1)
                    AddSlot(new Vector1MaterialSlot(id, Names[i], Fields[i], SlotType.Output, 0, Fragment));
                else if (Widths[i] == 4)
                    AddSlot(new Vector4MaterialSlot(id, Names[i], Fields[i], SlotType.Output, Vector4.one, Fragment));
                else AddSlot(new Vector3MaterialSlot(id, Names[i], Fields[i], SlotType.Output, Vector3.zero, Fragment));
            }
            RemoveSlotsNameNotMatching(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
        }
        public override void GenerateNodeCode(ShaderStringBuilder builder, GenerationMode generationMode)
        {
            string local = GetVariableNameForSlot(1) + "_scene";
            builder.AppendLine("WhimSceneLightingData {0} = WhimSceneLighting({1});", local, GetSlotValue(0, generationMode));
            for (int i = 0; i < Names.Length; i++)
                builder.AppendLine("$precision{0} {1} = {2}.{3};", Widths[i] == 1 ? "" : Widths[i].ToString(),
                    GetVariableNameForSlot(i + 1), local, Fields[i]);
        }
    }
}
