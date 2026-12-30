using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    // The report owns only three small display textures. Neither the temporary
    // compiled shader nor the preview scene survives the comparison.
    internal sealed class WhimShaderImportComparison : IDisposable
    {
        internal const int Size = 288, Gain = 8;
        internal readonly Texture2D[] images = new Texture2D[3];
        internal int covered, convertedQueue;
        internal float mean, peak, alpha;
        bool fullscreen;
        internal string Summary => covered == 0 ? "No visible pixels. Check the forward pass and material." :
            $"RGB mean absolute error {mean:G4}   ·   RGB max {peak:G4}   ·   Alpha max {alpha:G4}\n" +
            $"{(fullscreen ? "Fullscreen" : "Forward sphere")}, {covered:N0} visible pixels. Difference shows absolute RGB ×{Gain}.";

        internal static WhimShaderImportComparison Render(WhimShaderLabImport.Report report, Shader source,
            Material material = null, Action checkpoint = null, Mesh mesh = null)
        {
            if (!report.Ready || source == null || material != null && material.shader != source)
                throw new InvalidOperationException("Select a material using the source shader.");
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset)
                throw new InvalidOperationException("Comparison requires an active URP renderer.");
            var result = new WhimShaderImportComparison();
            var previous = RenderTexture.active;
            var stack = VolumeManager.instance.stack;
            bool async = ShaderUtil.allowAsyncCompilation;
            Shader converted = null;
            Material a = null, b = null;
            RenderTexture target = null;
            Texture2D readback = null;
            try
            {
                checkpoint?.Invoke();
                ShaderUtil.allowAsyncCompilation = false;
                converted = ShaderUtil.CreateShaderAsset(report.generatedShader, false);
                if (converted == null) throw new InvalidOperationException("Cannot compile the converted shader.");
                converted.hideFlags = HideFlags.HideAndDontSave;
                Check(source, "Original");
                Check(converted, "Converted");
                a = material == null ? new Material(source) : new Material(material);
                a.hideFlags = HideFlags.HideAndDontSave;
                // Unity can reapply Toggle/KeywordEnum drawers during cloning.
                // The material's actual enabled set is authoritative for the reference render.
                if (material != null) a.enabledKeywords = material.enabledKeywords;
                b = new Material(converted) { hideFlags = HideFlags.HideAndDontSave };
                result.convertedQueue = b.renderQueue;
                CopyValues(a, b);
                // Native Shader Graph keywords retain their original reference names.
                if (report.nativeGraph) b.shaderKeywords = a.shaderKeywords;
                foreach (var group in report.keywords)
                {
                    if (material == null) group.Apply(a, false, group.selected);
                    if (group.keyword != null) group.Apply(b, true, group.ActiveIndex(a));
                }
                // Render state defaults come from the generated shader. Overwriting
                // them here would hide missing material bindings after import.
                target = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                readback = new Texture2D(Size, Size, TextureFormat.RGBAHalf, false, true) { hideFlags = HideFlags.HideAndDontSave };
                using var renderer = new WhimPreviewRenderer();
                using var screen = report.fullscreen ? new WhimFullscreenPreview() : null;
                result.fullscreen = report.fullscreen;
                var properties = new MaterialPropertyBlock();
                Color[] Draw(Material m, string title)
                {
                    checkpoint?.Invoke();
                    if (screen != null) screen.Draw(m, properties, target);
                    else renderer.RenderMaterial(m, properties, WhimShaderPreviewMode.ThreeD, target, useSRP: true, mesh: mesh);
                    Check(m.shader, title);
                    RenderTexture.active = target;
                    readback.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
                    RenderTexture.active = previous;
                    return readback.GetPixels();
                }
                var original = Draw(a, "Original");
                var imported = Draw(b, "Converted");
                checkpoint?.Invoke();
                result.Compare(original, imported);
                return result;
            }
            catch { result.Dispose(); throw; }
            finally
            {
                ShaderUtil.allowAsyncCompilation = async;
                RenderTexture.active = previous;
                VolumeManager.instance.stack = stack;
                if (target != null) RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(readback);
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
                Object.DestroyImmediate(converted);
            }
        }

        static void Check(Shader shader, string label)
        {
            var errors = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity == ShaderCompilerMessageSeverity.Error)
                .Take(3).Select(m => m.message).ToArray();
            if (errors.Length != 0 || !shader.isSupported)
                throw new InvalidOperationException(label + " shader is unsupported or failed compilation. " + string.Join("\n", errors));
        }

        // Only exposed values cross the boundary. Pipeline keywords and pass
        // overrides belong to each shader's own implementation.
        static void CopyValues(Material from, Material to)
        {
            for (int i = 0; i < from.shader.GetPropertyCount(); i++)
            {
                int id = from.shader.GetPropertyNameId(i);
                if (!to.HasProperty(id)) continue;
                switch (from.shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Texture:
                        to.SetTexture(id, from.GetTexture(id));
                        to.SetTextureScale(id, from.GetTextureScale(id));
                        to.SetTextureOffset(id, from.GetTextureOffset(id));
                        break;
                    case ShaderPropertyType.Color: to.SetColor(id, from.GetColor(id)); break;
                    case ShaderPropertyType.Vector: to.SetVector(id, from.GetVector(id)); break;
                    case ShaderPropertyType.Int: to.SetFloat(id, from.GetInteger(id)); break;
                    default: to.SetFloat(id, from.GetFloat(id)); break;
                }
            }
        }

        void Compare(Color[] a, Color[] b)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            var diff = new Color[a.Length];
            Color Display(Color c)
            {
                c.a = 1;
                return linear ? c.gamma : c;
            }
            double sum = 0;
            for (int i = 0; i < a.Length; i++)
            {
                Color d = a[i] - b[i];
                d = new Color(Mathf.Abs(d.r), Mathf.Abs(d.g), Mathf.Abs(d.b), Mathf.Abs(d.a));
                if (float.IsNaN(d.r + d.g + d.b + d.a) || float.IsInfinity(d.r + d.g + d.b + d.a))
                    throw new InvalidOperationException("Non-finite pixel in shader comparison.");
                if (!a[i].Equals(Color.clear) || !b[i].Equals(Color.clear)) covered++;
                sum += d.r + d.g + d.b;
                peak = Mathf.Max(peak, d.maxColorComponent);
                alpha = Mathf.Max(alpha, d.a);
                a[i] = Display(a[i]);
                b[i] = Display(b[i]);
                diff[i] = Display(d * Gain);
            }
            mean = covered == 0 ? 0 : (float)(sum / (3 * covered));
            for (int i = 0; i < images.Length; i++)
            {
                var texture = images[i] = new Texture2D(Size, Size, TextureFormat.RGB24, false)
                    { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                texture.SetPixels(i == 0 ? a : i == 1 ? b : diff);
                texture.Apply(false, false);
            }
        }

        public void Dispose()
        {
            foreach (var image in images) Object.DestroyImmediate(image);
        }
    }
}
