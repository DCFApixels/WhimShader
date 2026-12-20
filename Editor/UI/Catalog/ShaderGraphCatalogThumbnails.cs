// Copied from WhimTex. Copyright (c) 2026 Mikhail, MIT. Only model/path adapters differ.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    internal static class ShaderGraphCatalogThumbnails
    {
        internal const string Folder = "Packages/com.dcfapixels.whimshader/Editor/UI/Thumbnails/";
        internal const int DisplaySize = 32, RowHeight = 35;
        [Serializable] internal sealed class Manifest { public Entry[] entries; }
        [Serializable] internal sealed class Entry { public string kind; public Rect uv; }
        static Dictionary<string, (Texture2D atlas, Rect uv)> regions;

        // Reuse the WhimTex atlas for related native Shader Graph nodes. Resolve only
        // thumbnails here: compact icons, category colors and node identities stay intact.
        internal static string ResolveKind(string kind) => kind switch
        {
            // Texture resources and reads share the same reference landscape.
            "SampleTexture2DLOD" or "SampleTexture2DArray" or "SampleTexture3D" or
            "SampleCubemap" or "SampleReflectedCubemap" or "SampleVirtualTexture" or
            "GatherTexture2D" or "SampleElementTexture" => "SampleTexture",
            "Texture2DAsset" or "Texture2DArrayAsset" or "Texture3DAsset" or
            "CubemapAsset" or "ProceduralVirtualTexture" or "DefaultTexture" => "SampleTexture",
            "URPSampleBuffer" or "FilterInput" or "SceneColor" or "TerrainTexture" or
            "Self" or "LightTexture" or "Preview" => "SampleInput",
            "FilterTexelSize" or "ElementTextureSize" or "Size" => "TextureSize",

            // Value, coordinate and matrix families.
            "Integer" or "Slider" or "Parameter" => "Value",
            "Matrix2x2" or "Matrix3x3" or "Matrix4x4" or "TransformationMatrix" => "MatrixConstruction",
            "Gradient" or "DefaultGradient" => "SampleGradient",
            "Color" or "VertexColor" or "ElementTint" => "MixColor",
            "InstanceID" or "VertexID" or "EyeIndex" or "SliceIndex/CubemapFace" => "InstanceIndex",
            "Position" or "ScreenPosition" => "CanvasPosition",
            "NormalVector" or "TangentVector" or "BitangentVector" or
            "ViewDirection" or "ViewVector" => "Normalize",
            "ElementLayoutUV" or "ElementTextureUV" or "NormalizeFilterUV" => "UV",
            "ParticleTexcoords" or "Texcoords" => "UV",
            "Transforms" => "Transform",
            "AnimFrame" or "FlipbookBlending" => "Flipbook",

            // Equivalent operations, or the closest visual example of their family.
            "DegreesToRadians" or "RadiansToDegrees" => "ConvertAngle",
            "NormalFromHeight" or "NormalFromTexture" => "HeightToNormal",
            "ColorspaceConversion" => "ConvertColor",
            "InvertColors" => "OneMinus",
            "Flip" => "Negate",
            "ElementOpacity" => "SetAlpha",
            "Rotate" => "TransformUV",
            "TilingAndOffset" => "TileUV",
            "Spherize" => "BulgePinch",
            "SplitTextureTransform" => "Split",
            "Dropdown" or "Keyword" or "RenderTypeBranch" => "Switch",
            "BranchOnInputConnection" => "Select",
            "Polygon" => "Shape",
            "MainLightDirection" => "LightDirection",
            "Ambient" or "BakedGI" or "ReflectionProbe" => "NormalLighting",

            // Master Stack entries use descriptor keys, independent of the display label.
            "WhimColor" or "WhimBakedAlbedo" or "BaseColor" or "SpriteColor" or "FullscreenColor" => "MixColor",
            "FullscreenEyeDepth" or "FullscreenLinear01Depth" or "FullscreenRawDepth" => "SceneDepth",
            "WhimBakedEmission" or "Emission" => "LightColor",
            "Normal" or "NormalTS" or "NormalOS" or "NormalWS" => "NormalEncode",
            "Metallic" => "MetalReflectance",
            "Specular" => "DielectricSpecular",
            "CoatSmoothness" => "Smoothness",
            "Occlusion" => "HeightToAO",
            "Alpha" or "NormalAlpha" or "MAOSAlpha" => "SetAlpha",
            "AlphaClipThreshold" => "Step",
            "SpriteMask" or "CoatMask" => "ChannelMask",
            "MotionVector" => "VectorDisplacement",
            "RightTopBack" or "LeftBottomFront" => "Triplanar",
            "AbsorptionStrength" => "LightAttenuation",
            _ => kind
        };

        static void LoadAtlas(string name)
        {
            var atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + name + ".png");
            var json = AssetDatabase.LoadAssetAtPath<TextAsset>(Folder + name + ".json");
            if (atlas == null || json == null) return;
            var manifest = JsonUtility.FromJson<Manifest>(json.text);
            if (manifest?.entries == null) return;
            foreach (var entry in manifest.entries)
                regions[entry.kind] = (atlas, entry.uv);
        }

        internal static bool TryGet(string kind, out Texture2D texture, out Rect uv)
        {
            texture = null; uv = default;
            if (string.IsNullOrEmpty(kind)) return false;
            if (regions == null)
            {
                regions = new();
                LoadAtlas("Catalog");
                LoadAtlas("WhimShader");
            }
            if (!regions.TryGetValue(ResolveKind(kind), out var region) || region.atlas == null) return false;
            texture = region.atlas; uv = region.uv;
            return true;
        }

        internal static float Height(string kind, float compactHeight) =>
            WhimShaderUserSettings.GraphCatalogThumbnails && TryGet(kind, out _, out _) ? RowHeight : compactHeight;

        internal static void Reset() => regions = null;
        internal static ToolbarMenu CreateSelector(Action changed)
        {
            var menu = new ToolbarMenu { name = "catalog-display" };
            menu.style.flexShrink = 0;
            void Sync() { menu.text = WhimShaderUserSettings.GraphCatalogThumbnails ? "Thumbnails" : "Compact"; changed(); }
            menu.text = WhimShaderUserSettings.GraphCatalogThumbnails ? "Thumbnails" : "Compact";
            menu.menu.AppendAction("Compact", _ => WhimShaderUserSettings.GraphCatalogThumbnails = false,
                _ => !WhimShaderUserSettings.GraphCatalogThumbnails ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            menu.menu.AppendAction("Thumbnails", _ => WhimShaderUserSettings.GraphCatalogThumbnails = true,
                _ => WhimShaderUserSettings.GraphCatalogThumbnails ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            menu.RegisterCallback<AttachToPanelEvent>(_ => { WhimShaderUserSettings.CatalogDisplayChanged += Sync; Sync(); });
            menu.RegisterCallback<DetachFromPanelEvent>(_ => WhimShaderUserSettings.CatalogDisplayChanged -= Sync);
            return menu;
        }
    }

    internal sealed class ShaderGraphCatalogPreview : VisualElement
    {
        static StyleSheet sheet;
        readonly ShaderGraphCatalogIcon icon = new();
        readonly Image preview = new() { pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit };
        internal ShaderGraphCatalogPreview()
        {
            pickingMode = PickingMode.Ignore;
            AddToClassList("whimshader-graph-catalog-preview");
            if (sheet == null) sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(ShaderGraphCatalogThumbnails.Folder + "ShaderGraphCatalogThumbnails.uss");
            if (sheet != null) styleSheets.Add(sheet);
            Add(icon); Add(preview);
        }
        internal void Bind(ShaderGraphCatalogIcon.Appearance appearance)
        {
            icon.Bind(appearance);
            Texture2D texture = null; Rect uv = default;
            bool available = WhimShaderUserSettings.GraphCatalogThumbnails && ShaderGraphCatalogThumbnails.TryGet(appearance.kind, out texture, out uv);
            EnableInClassList("whimshader-graph-catalog-preview--large", available);
            if (available)
            {
                bool regionChanged = preview.image != texture || preview.uv != uv;
                preview.image = texture; preview.uv = uv;
                // Recycled rows can retain geometry when only the atlas region changes.
                if (regionChanged) preview.MarkDirtyRepaint();
            }
            else preview.image = null;
            preview.style.display = available ? DisplayStyle.Flex : DisplayStyle.None;
            icon.style.display = available ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
