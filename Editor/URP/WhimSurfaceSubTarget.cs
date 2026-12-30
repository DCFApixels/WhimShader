// Native pass composition targets Unity URP 17.7.0. See Shaders/Unity-NOTICE.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering.Universal;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using static Unity.Rendering.Universal.ShaderUtils;

namespace DCFApixels.WhimShader
{
    [GenerateBlocks("WhimShader")]
    internal struct WhimSurfaceBlocks
    {
        public static readonly BlockFieldDescriptor Geometry = new BlockFieldDescriptor(
            "VertexDescription", "WhimGeometry", "Geometry", "VERTEXDESCRIPTION_WHIMGEOMETRY",
            new FloatControl(0), ShaderStage.Vertex);
        public static readonly BlockFieldDescriptor Color = new BlockFieldDescriptor(
            "SurfaceDescription", "WhimColor", "Color", "SURFACEDESCRIPTION_WHIMCOLOR",
            new ColorControl(UnityEngine.Color.grey, true), ShaderStage.Fragment);
        public static readonly BlockFieldDescriptor BakedAlbedo = new BlockFieldDescriptor(
            "SurfaceDescription", "WhimBakedAlbedo", "Baked Albedo", "SURFACEDESCRIPTION_WHIMBAKEDALBEDO",
            new ColorControl(UnityEngine.Color.grey, false), ShaderStage.Fragment);
        public static readonly BlockFieldDescriptor BakedEmission = new BlockFieldDescriptor(
            "SurfaceDescription", "WhimBakedEmission", "Baked Emission", "SURFACEDESCRIPTION_WHIMBAKEDEMISSION",
            new ColorControl(UnityEngine.Color.black, true), ShaderStage.Fragment);
    }

    // Allow projects to customize pass setup while retaining the Whim Surface settings UI.
    internal class WhimSurfaceSubTarget : UniversalSubTarget
    {
        [SerializeField] internal List<WhimCustomPass> customPasses = new();
        [SerializeField] internal WhimLightingVariants lightingVariants;
        [SerializeField] internal WhimImportedStates importedStates;
        [SerializeField] internal int importedQueue = -1;
        [SerializeField] bool useTargetStates;
        [SerializeField] bool useFullLighting;
        internal bool HasImportedStates => importedStates.Any || importedQueue >= 0 || customPasses.Any(p => p.importedStates.Any);
        internal bool HasImportedLighting => lightingVariants.imported || customPasses.Any(p => p.lightingVariants.imported);
        internal bool UseImportedStates => !useTargetStates;
        internal bool MatchSourceLighting => !useFullLighting;
        internal const string PackageRoot = "Packages/com.dcfapixels.whimshader/";
        internal const string ShaderRoot = PackageRoot + "Shaders/";
        const string NativeRoot = "Packages/com.unity.render-pipelines.universal/";
        const string NativeIncludes = NativeRoot + "Editor/ShaderGraph/Includes/";

        internal static readonly BlockFieldDescriptor[] FragmentBlocks =
        {
            WhimSurfaceBlocks.Color,
            BlockFields.SurfaceDescription.Alpha,
            BlockFields.SurfaceDescription.AlphaClipThreshold,
            BlockFields.SurfaceDescription.NormalWS,
            BlockFields.SurfaceDescription.Smoothness,
        };

        static readonly BlockFieldDescriptor[] MetaBlocks =
        {
            WhimSurfaceBlocks.BakedAlbedo, WhimSurfaceBlocks.BakedEmission,
            BlockFields.SurfaceDescription.Alpha, BlockFields.SurfaceDescription.AlphaClipThreshold,
        };

        // Mirror the pass inclusion rules in URP 17.7 LitSubShader without running
        // target setup, allocating shader descriptors or changing the live graph.
        internal bool IncludesPass(WhimShaderPassSwitchNode.Choice pass) => pass.flag switch
        {
            2 => target.castShadows || target.allowMaterialOverride,
            4 => target.needsDepthOnlyPass,
            _ => true
        };

        internal bool UsesBlock(WhimShaderPassSwitchNode.Choice pass, BlockFieldDescriptor block)
        {
            if (block == WhimSurfaceBlocks.Geometry) return true;
            if (block.shaderStage == ShaderStage.Vertex)
            {
                if (pass.flag != 16) return CoreBlockMasks.Vertex.Contains(block);
                var motion = target.additionalMotionVectorMode == AdditionalMotionVectorMode.Custom
                    ? CoreBlockMasks.CustomMotionVectorVertex : CoreBlockMasks.MotionVectorVertex;
                return motion.Contains(block);
            }
            var mask = pass.flag switch
            {
                1 or 0 => FragmentBlocks, // Custom passes copy Forward.
                8 => CoreBlockMasks.FragmentDepthNormals,
                32 => MetaBlocks,
                _ => CoreBlockMasks.FragmentAlphaOnly
            };
            return mask.Contains(block);
        }

        internal static readonly BlockFieldDescriptor[] InitialBlocks =
        {
            BlockFields.VertexDescription.Position, WhimSurfaceBlocks.Color,
            BlockFields.SurfaceDescription.Alpha,
        };

        static readonly BlockFieldDescriptor[] OptionalBlocks =
        {
            BlockFields.VertexDescription.Normal, BlockFields.VertexDescription.Tangent,
            BlockFields.SurfaceDescription.AlphaClipThreshold,
            BlockFields.SurfaceDescription.NormalWS, BlockFields.SurfaceDescription.Smoothness,
            WhimSurfaceBlocks.BakedAlbedo, WhimSurfaceBlocks.BakedEmission,
        };

        internal static readonly BlockFieldDescriptor Motion = UniversalBlockFields.VertexDescription.MotionVector;
        internal static IEnumerable<BlockFieldDescriptor> SupportedBlocks =>
            InitialBlocks.Concat(OptionalBlocks).Append(Motion).Append(WhimSurfaceBlocks.Geometry);

        internal static string[] BlockPath(BlockFieldDescriptor block)
        {
            if (block == WhimSurfaceBlocks.BakedAlbedo || block == WhimSurfaceBlocks.BakedEmission)
                return new[] { "Lightmapping", block.displayName };
            if (block == BlockFields.SurfaceDescription.NormalWS || block == BlockFields.SurfaceDescription.Smoothness)
                return new[] { "Depth Normals", block.displayName };
            return new[] { block.displayName };
        }

        internal static void PrepareBlock(GraphData graph, BlockFieldDescriptor descriptor)
        {
            if (descriptor == Motion)
                graph.activeTargets.OfType<UniversalTarget>().Single().additionalMotionVectorMode = AdditionalMotionVectorMode.Custom;
        }

        internal static BlockNode EnsureBlock(GraphData graph, BlockFieldDescriptor descriptor, string migrationId = null)
        {
            var context = descriptor.shaderStage == ShaderStage.Vertex ? graph.vertexContext : graph.fragmentContext;
            var block = context.blocks.Select(b => b.value).FirstOrDefault(b => b.descriptor == descriptor);
            if (block != null) return block;
            PrepareBlock(graph, descriptor);
            block = descriptor == WhimSurfaceBlocks.Geometry ? new WhimGeometryBlock() : new BlockNode();
            block.Init(descriptor);
            WhimGeometryStack.AddBlock(graph, block, context, migrationId);
            return block;
        }

        internal static void SyncOutputs(GraphData graph, bool wasClipping = false)
        {
            var urp = graph.activeTargets.OfType<UniversalTarget>().FirstOrDefault();
            if (urp?.activeSubTarget is not WhimSurfaceSubTarget) return;
            var threshold = BlockFields.SurfaceDescription.AlphaClipThreshold;
            if (urp.alphaClip) EnsureBlock(graph, threshold);
            else if (wasClipping)
            {
                var block = graph.fragmentContext.blocks.Select(b => b.value).FirstOrDefault(b => b.descriptor == threshold);
                var slot = block?.FindInputSlot<MaterialSlot>(0);
                if (slot?.IsUsingDefaultValue() == true) graph.RemoveNode(block);
            }
            if (urp.additionalMotionVectorMode == AdditionalMotionVectorMode.Custom) EnsureBlock(graph, Motion);
            graph.UpdateActiveBlocks(graph.GetActiveBlocksForAllActiveTargets());
        }

        public WhimSurfaceSubTarget() { displayName = "Whim Surface"; }
        public override int latestVersion => 1;
        protected override ShaderID shaderID => ShaderID.SG_Lit;
        public override bool IsActive() => true;
        internal override bool supportsStencilOverride => true;

        // Compose the current engine's descriptors instead of freezing its keyword tables.
        // Never install this helper as the graph's active subtarget.
        UniversalLitSubTarget NativeLit() => new UniversalLitSubTarget
        {
            target = target,
            normalDropOffSpace = NormalDropOffSpace.World,
            workflowMode = WorkflowMode.Metallic,
            clearCoat = false,
            blendModePreserveSpecular = false,
        };

        public override void Setup(ref TargetSetupContext context)
        {
            WhimShaderURP.RequireVersion();
            var ids = new HashSet<string>();
            foreach (var pass in customPasses)
            {
                if (string.IsNullOrEmpty(pass.id) || !ids.Add(pass.id))
                    throw new InvalidOperationException("Missing or duplicate custom pass ID.");
                var error = WhimCustomPass.Error(customPasses, pass, pass.name, false) ??
                    WhimCustomPass.Error(customPasses, pass, pass.lightMode, true);
                if (error != null) throw new InvalidOperationException($"Custom pass '{pass.name}': {error}");
            }
            target.customEditorGUI = WhimShaderMaterialGUI.CustomEditorName;
            base.Setup(ref context);
            var nativeContext = new TargetSetupContext(context.assetCollection);
            // This isolated context must carry the override before Lit installs its default.
            // SetupFinalize embeds it in each copied SubShader, including older saved graphs.
            nativeContext.AddCustomEditorForRenderPipeline(target.customEditorGUI, typeof(UniversalRenderPipelineAsset));
            NativeLit().Setup(ref nativeContext);
            nativeContext.SetupFinalize();
            foreach (var original in nativeContext.subShaders)
            {
                var subShader = original;
                if (!useTargetStates && importedQueue >= 0 && importedQueue <= 5000)
                {
                    int delta = importedQueue - 2000;
                    subShader.renderQueue = "Geometry" + (delta == 0 ? "" : delta.ToString("+0;-0"));
                }
                // Forward-only opaque objects must not be classified as deferred Lit.
                subShader.customTags = UniversalTarget.kComplexLitMaterialTypeTag;
                subShader.passes = new PassCollection();
                var forward = original.passes.First(p => p.descriptor.lightMode == "UniversalForward").descriptor;
                PassDescriptor customTemplate = default;
                var preview = passSwitches?.preview ?? default;
                foreach (var item in original.passes)
                {
                    var pass = item.descriptor;
                    if (pass.lightMode == "UniversalGBuffer" || pass.lightMode == "Universal2D") continue;
                    bool isForward = pass.lightMode == "UniversalForward";
                    bool isMeta = pass.lightMode == "Meta";
                    if (isForward)
                    {
                        pass.displayName = "Whim Forward";
                        pass.lightMode = "UniversalForwardOnly";
                        // Keep SHADERPASS_FORWARD: native vertex GI paths key off this value.
                        pass.validPixelBlocks = FragmentBlocks;
                    }
                    else if (pass.lightMode == "DepthNormals")
                        pass.lightMode = "DepthNormalsOnly";
                    else if (isMeta)
                        pass.validPixelBlocks = MetaBlocks;

                    // Alpha may depend on a lighting node. Give auxiliary passes the same
                    // context and variants instead of silently substituting preview lighting.
                    pass.requiredFields = MergeFields(pass.requiredFields, forward.requiredFields);
                    pass.keywords = MergeKeywords(pass.keywords, forward.keywords);
                    pass.defines = pass.defines == null ? new DefineCollection() : new DefineCollection(pass.defines);
                    if (!target.receiveShadows && !target.allowMaterialOverride)
                        pass.defines.Add(new KeywordDescriptor { referenceName = "_RECEIVE_SHADOWS_OFF",
                            type = KeywordType.Boolean, definition = KeywordDefinition.Predefined }, 1);
                    pass.includes = BuildIncludes(pass.includes, forward.includes);
                    if (isForward && preview.Inspecting)
                    {
                        pass.requiredFields = MergeFields(pass.requiredFields, new FieldCollection {
                            StructFields.Varyings.positionWS, StructFields.Varyings.normalWS
                        });
                        pass.defines.Add(new KeywordDescriptor {
                            referenceName = preview.stage == WhimPreviewStage.Geometry ?
                                "WHIM_INSPECT_GEOMETRY" : "WHIM_INSPECT_VERTEX",
                            type = KeywordType.Boolean, definition = KeywordDefinition.Predefined
                        }, 1);
                    }
                    if (isForward) customTemplate = pass;
                    if (isForward && !useTargetStates) pass.renderStates = importedStates.Apply(pass.renderStates);
                    if (!useFullLighting) pass.keywords = lightingVariants.Apply(pass.keywords);
                    if (preview.solo == null)
                    {
                        WhimGeometryProgram.Configure(ref pass, passSwitches?.geometryGraph, WhimShaderPassSwitchNode.Flag(pass.lightMode));
                        subShader.passes.Add(pass, item.fieldConditions);
                    }
                }
                foreach (var definition in customPasses)
                {
                    if (preview.solo != null && definition != preview.solo) continue;
                    var pass = definition.Build(customTemplate);
                    if (!useTargetStates) pass.renderStates = definition.importedStates.Apply(pass.renderStates);
                    if (!useFullLighting) pass.keywords = definition.lightingVariants.Apply(pass.keywords);
                    WhimGeometryProgram.Configure(ref pass, passSwitches?.geometryGraph, definition);
                    // A solo preview draws just this descriptor on the preview camera's
                    // normal forward route. Its states and branch still belong to the custom pass.
                    if (preview.solo != null) pass.lightMode = customTemplate.lightMode;
                    pass.useInPreview = preview.solo != null || preview.combined;
                    subShader.passes.Add(pass);
                }
                context.AddSubShader(subShader);
            }
            foreach (string file in new[] { "WhimLightingContext.hlsl", "WhimLighting.hlsl",
                "WhimContextFromVaryings.hlsl", "WhimVaryings.hlsl", "WhimForwardPass.hlsl", "WhimMetaPass.hlsl",
                "WhimGeometryContext.hlsl", "WhimGeometry.hlsl" })
            {
                string guid = AssetDatabase.AssetPathToGUID(ShaderRoot + file);
                if (!string.IsNullOrEmpty(guid))
                    context.AddAssetDependency(new GUID(guid), AssetCollection.Flags.SourceDependency);
            }
            foreach (string file in new[] { "WhimSurfaceSubTarget.cs", "WhimCustomPass.cs", "WhimGeometryProgram.cs" })
            {
                string scriptGuid = AssetDatabase.AssetPathToGUID(PackageRoot + "Editor/URP/" + file);
                if (!string.IsNullOrEmpty(scriptGuid))
                    context.AddAssetDependency(new GUID(scriptGuid), AssetCollection.Flags.SourceDependency);
            }
        }

        internal static FieldCollection MergeFields(FieldCollection first, FieldCollection second)
        {
            var result = new FieldCollection();
            var seen = new HashSet<FieldDescriptor>();
            foreach (var collection in new[] { first, second })
                if (collection != null) foreach (var item in collection)
                    if (seen.Add(item.field)) result.Add(item.field);
            return result;
        }

        static KeywordCollection MergeKeywords(KeywordCollection first, KeywordCollection second)
        {
            var result = new KeywordCollection();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var collection in new[] { first, second })
                if (collection != null) foreach (var item in collection)
                {
                    var keyword = item.descriptor;
                    // URP uses the empty prefix for several unrelated multi_compile
                    // groups, including main light shadows and additional lights.
                    string key = keyword.referenceName;
                    if (keyword.type == KeywordType.Enum && keyword.entries != null)
                        key += ":" + string.Join("|", keyword.entries.Select(e => e.referenceName));
                    if (seen.Add(key)) result.Add(keyword, item.fieldConditions);
                }
            return result;
        }

        static IncludeCollection BuildIncludes(IncludeCollection original, IncludeCollection forward)
        {
            var result = new IncludeCollection();
            // APV/DOTS/render-layer pragma includes must precede the core library everywhere.
            foreach (var include in forward)
                if (include.location == IncludeLocation.Pregraph) Copy(include);
            foreach (var include in original)
                if (include.location == IncludeLocation.Pregraph) Copy(include);
            result.Add(ShaderRoot + "WhimLightingContext.hlsl", IncludeLocation.Pregraph);
            foreach (var include in original)
            {
                if (include.location != IncludeLocation.Postgraph) continue;
                string replacement = include.path == NativeIncludes + "Varyings.hlsl" ? "WhimVaryings.hlsl"
                    : include.path == NativeIncludes + "PBRForwardPass.hlsl" ? "WhimForwardPass.hlsl"
                    : include.path == NativeIncludes + "LightingMetaPass.hlsl" ? "WhimMetaPass.hlsl" : null;
                if (replacement != null)
                    result.Add(ShaderRoot + replacement, include.location, include.fieldConditions, include.shouldIncludeWithPragmas);
                else Copy(include);
            }
            return result;

            void Copy(IncludeDescriptor include) => result.AddInternal(include.guid, include.path,
                include.location, include.fieldConditions, include.shouldIncludeWithPragmas);
        }

        public override void GetFields(ref TargetFieldContext context) => NativeLit().GetFields(ref context);
        [NonSerialized] internal WhimShaderPassSwitchNode.Generation passSwitches;

        public override void GetActiveBlocks(ref TargetActiveBlockContext context)
        {
            if (context.pass.HasValue) passSwitches?.Select(context.pass.Value.lightMode);
            // UniversalTarget inserts BaseColor before invoking the subtarget.
            context.activeBlocks.Remove(BlockFields.SurfaceDescription.BaseColor);
            context.AddBlock(WhimSurfaceBlocks.Geometry, !context.pass.HasValue && context.currentBlocks.Contains(WhimSurfaceBlocks.Geometry));
            context.AddBlock(WhimSurfaceBlocks.Color);
            context.AddBlock(BlockFields.SurfaceDescription.Alpha);
            // URP pre-populates the vertex inputs. Only request their defaults during generation.
            foreach (var optional in OptionalBlocks)
            {
                context.activeBlocks.Remove(optional);
                context.AddBlock(optional, context.pass.HasValue || context.currentBlocks.Contains(optional) ||
                    (optional == BlockFields.SurfaceDescription.AlphaClipThreshold && target.alphaClip));
            }
            context.AddBlock(UniversalBlockFields.VertexDescription.MotionVector,
                target.additionalMotionVectorMode == AdditionalMotionVectorMode.Custom);
        }
        public override void CollectShaderProperties(PropertyCollector collector, GenerationMode generationMode)
        {
            NativeLit().CollectShaderProperties(collector, generationMode);
            if (!generationMode.IsPreview()) return;

            // SG 17.7 gathers subshader properties with pass=null, before creating per-pass
            // virtual blocks. Our compact stack deliberately omits those blocks from that
            // query, so supply their preview uniforms here using the native slot descriptors.
            foreach (var descriptor in OptionalBlocks)
            {
                var block = new BlockNode();
                block.Init(descriptor); // Detached: never add a hidden node to the graph.
                var defaults = new PropertyCollector();
                block.FindInputSlot<MaterialSlot>(0).AddDefaultProperty(defaults, generationMode);
                foreach (var property in defaults.properties)
                {
                    // Real blocks have already contributed their properties. Preserve their
                    // values and let PreviewManager/its MPB continue updating them normally.
                    if (collector.properties.Any(existing => existing.referenceName == property.referenceName))
                        continue;
                    // PreviewManager only tracks its own temporary blocks. A hidden ShaderLab
                    // property initializes our detached defaults on every new preview Material,
                    // without a service-side patch or resetting values in ProcessPreviewMaterial.
                    property.generatePropertyBlock = true;
                    property.hidden = true;
                    collector.AddShaderProperty(property);
                }
            }
        }
        public override void ProcessPreviewMaterial(Material material) => NativeLit().ProcessPreviewMaterial(material);
        public override void GetPropertiesGUI(ref TargetPropertyGUIContext context, Action onChange, Action<string> registerUndo)
        {
            int start = context.childCount;
            AddSurfaceOptions(ref context, onChange, registerUndo);
            AddImportOptions(context, onChange, registerUndo);
            // Unity's Graph Settings also draws the subtarget. Scope the duplicate
            // rows so the WhimShader dock can hide them without hiding other targets.
            for (int i = start; i < context.childCount; i++)
                context[i].AddToClassList("whimshader-surface-option");
        }

        internal void AddSurfaceOptions(ref TargetPropertyGUIContext context, Action onChange, Action<string> registerUndo)
        {
            target.AddDefaultMaterialOverrideGUI(ref context, onChange, registerUndo);
            target.AddDefaultSurfacePropertiesGUI(ref context, onChange, registerUndo, showReceiveShadows: true);
        }

        internal void AddImportOptions(TargetPropertyGUIContext context, Action onChange, Action<string> registerUndo)
        {
            if (HasImportedStates)
                context.AddProperty("Use Imported States", "Keep imported material bindings, exact blending and render queue. Disable to use the graph settings alone.", 0,
                    new UnityEngine.UIElements.Toggle { name = "use-imported-states", value = UseImportedStates }, evt =>
                    {
                        if (useTargetStates == !evt.newValue) return;
                        registerUndo("Change Imported Render States");
                        useTargetStates = !evt.newValue;
                        onChange();
                    });
            if (HasImportedLighting)
                context.AddProperty("Match Source Lighting", "Use the light and reflection probe variants declared by each imported pass.", 0,
                    new UnityEngine.UIElements.Toggle { name = "match-source-lighting", value = MatchSourceLighting }, evt =>
                    {
                        if (useFullLighting == !evt.newValue) return;
                        registerUndo("Change Imported Lighting Variants");
                        useFullLighting = !evt.newValue;
                        onChange();
                    });
        }
    }
}
