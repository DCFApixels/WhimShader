using System;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    // Isolated fullscreen preview. The editor never installs a renderer feature
    // or borrows a scene camera's live color buffer.
    internal sealed class WhimFullscreenPreview : IDisposable
    {
        Texture2D pattern;
        Texture2D source;
        WhimFullscreenInput mode;
        Camera camera;
        WhimFullscreenCapture snapshot;
        string captureError;
        internal RenderTexture Geometry => snapshot?.geometry;
        internal bool SquareInput => mode != WhimFullscreenInput.Image;
        internal Texture Input
        {
            get
            {
                if (mode == WhimFullscreenInput.Image || mode == WhimFullscreenInput.Camera && camera == null && snapshot == null)
                    return source != null ? source : pattern != null ? pattern : pattern = Pattern();
                if (captureError != null) throw new InvalidOperationException(captureError);
                if (snapshot?.Valid != true)
                {
                    snapshot?.Dispose();
                    try { snapshot = WhimFullscreenCapture.Create(mode, camera); }
                    catch (Exception error)
                    {
                        // Never start another camera request for each remaining node on failure.
                        captureError = error.Message;
                        throw;
                    }
                }
                return snapshot.color;
            }
        }

        internal void Select(WhimFullscreenInput input, Texture2D image, Camera view)
        {
            mode = input;
            source = image;
            camera = view;
            captureError = null;
            snapshot?.Dispose();
            snapshot = null;
        }

        static Texture2D Pattern()
        {
            const int size = 256;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x + .5f) / size, v = (y + .5f) / size;
                var c = Color.Lerp(new Color(.025f, .04f, .14f), new Color(.2f, .63f, .87f), v);
                if (v < .35f + .19f * Mathf.Sin(8 * u) + .08f * Mathf.Cos(16 * u))
                    c = new Color(.035f, .17f, .19f);
                float distance = new Vector2(u - .68f, v - .65f).magnitude;
                if (distance < .205f) c = Color.Lerp(new Color(1, .24f, .02f), new Color(1, .94f, .38f), (v - .45f) * 2.5f);
                if (Mathf.Abs(distance - .24f) < .008f) c = Color.white;
                if (v < .12f) c = Color.HSVToRGB(u, .9f, .96f);
                pixels[y * size + x] = c;
            }
            var result = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
                { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            result.SetPixels32(pixels);
            result.Apply(false, true);
            return result;
        }

        internal void Bind(MaterialPropertyBlock block) => Bind(block, Input);

        void Bind(MaterialPropertyBlock block, Texture input)
        {
            block.SetTexture("_BlitTexture", input);
            block.SetTexture("_WhimCameraColor", input);
            block.SetTexture("_WhimOpaque", snapshot != null ? snapshot.opaque : input);
            block.SetTexture("_WhimScene", snapshot != null ? snapshot.geometry : Texture2D.blackTexture);
            block.SetVector("_WhimClip", snapshot?.clip ?? new Vector4(.1f, 10, 0, 0));
            block.SetVector("_BlitTexture_TexelSize", new Vector4(1f / input.width, 1f / input.height, input.width, input.height));
            block.SetVector("_BlitScaleBias", new Vector4(1, 1, 0, 0));
        }

        // Pin the replacements to the SG 17.7 preview stubs. The source camera's
        // depth is independent of the orthographic quad used to draw a node.
        internal static string BindNativeBuffer(string code)
        {
            if (string.IsNullOrEmpty(code)) return code;
            const string functions = "#include \"Packages/com.unity.shadergraph/ShaderGraphLibrary/Functions.hlsl\"";
            code = code.Replace(functions, functions +
                "\n#include \"Packages/com.dcfapixels.whimshader/Editor/URP/WhimFullscreenInputs.hlsl\"");
            code = Regex.Replace(code,
                @"((?:float|half)4\s+Unity_Universal_SampleBuffer_BlitSource_\w+\s*\(\s*\w+2\s+uv\s*\)\s*\{)\s*return\s+0\.0;",
                "$1 return SAMPLE_TEXTURE2D_LOD(_WhimCameraColor, whim_camera_point_clamp_sampler, uv, 0);");
            code = Regex.Replace(code,
                @"((?:float|half)3\s+Unity_Universal_SampleBuffer_NormalWorldSpace_\w+\s*\(\s*\w+2\s+uv\s*\)\s*\{)\s*return LatlongToDirectionCoordinate\(uv\);",
                "$1 return SHADERGRAPH_SAMPLE_SCENE_NORMAL(uv);");
            return Regex.Replace(code,
                @"(void\s+Unity_SceneDepth_(Linear01|Eye)_\w+\s*\([^)]*\)\s*\{)\s*(?:if\s*\(unity_OrthoParams\.w[^{}]*\{[^{}]*\}\s*else\s*\{[^{}]*\}|Out\s*=\s*Linear01Depth\([^;]+;)\s*\}",
                m => m.Groups[1].Value + "\n    Out = WhimEyeDepth(SHADERGRAPH_SAMPLE_SCENE_DEPTH(UV.xy))" +
                    (m.Groups[2].Value == "Linear01" ? " / _WhimClip.y" : "") + ";\n}");
        }

        internal void Draw(Material material, MaterialPropertyBlock properties, RenderTexture target, int pass = 0)
        {
            if (pass < 0 || pass >= material.passCount) throw new InvalidOperationException("Missing fullscreen pass.");
            // Native Sample Buffer addresses the camera texture in integer
            // screen pixels. A preview image must match the destination extent.
            var input = Input;
            RenderTexture scaled = null;
            var previous = RenderTexture.active;
            try
            {
                if (input.width != target.width || input.height != target.height)
                {
                    scaled = RenderTexture.GetTemporary(target.width, target.height, 0, RenderTextureFormat.ARGBHalf,
                        RenderTextureReadWrite.Linear);
                    Graphics.Blit(input, scaled);
                }
                Texture color = scaled != null ? scaled : input;
                Bind(properties, color);
                DrawPass(material, properties, target, pass, color);
            }
            finally
            {
                RenderTexture.active = previous;
                if (scaled != null)
                {
                    Bind(properties, input);
                    RenderTexture.ReleaseTemporary(scaled);
                }
            }
        }

        static void DrawPass(Material material, MaterialPropertyBlock properties, RenderTexture target, int pass, Texture color)
        {
            var screen = new Vector4(target.width, target.height, 1f / target.width, 1f / target.height);
            var parameters = new Vector4(screen.x, screen.y, 1 + screen.z, 1 + screen.w);
            using var cmd = new CommandBuffer { name = "WhimShader Fullscreen" };
            // Blend passes run over the existing camera color.
            cmd.Blit(color, target);
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, false, Color.clear);
            cmd.SetViewport(new Rect(0, 0, target.width, target.height));
            // A standalone procedural draw has no URP camera providing the pixel dimensions.
            cmd.SetGlobalVector("_ScreenSize", screen);
            cmd.SetGlobalVector("_ScreenParams", parameters);
            cmd.SetGlobalVector("_ScaledScreenParams", parameters);
            cmd.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1, properties);
            cmd.SetGlobalVector("_ScreenSize", Shader.GetGlobalVector("_ScreenSize"));
            cmd.SetGlobalVector("_ScreenParams", Shader.GetGlobalVector("_ScreenParams"));
            cmd.SetGlobalVector("_ScaledScreenParams", Shader.GetGlobalVector("_ScaledScreenParams"));
            Graphics.ExecuteCommandBuffer(cmd);
        }

        public void Dispose()
        {
            snapshot?.Dispose();
            snapshot = null;
            camera = null;
            if (pattern != null) Object.DestroyImmediate(pattern);
            pattern = null;
            source = null;
        }
    }
}
