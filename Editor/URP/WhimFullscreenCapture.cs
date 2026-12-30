using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    internal enum WhimFullscreenInput { Image, Scene3D, SceneView, Camera }

    // A single frozen frame is shared by every node in one window. Only the three small
    // render textures survive capture. No persistent camera, render pass or scene listener.
    internal sealed class WhimFullscreenCapture : IDisposable
    {
        const int Size = 512;
        internal RenderTexture color, geometry, opaque;
        internal Vector4 clip;
        internal bool Valid => color != null && color.IsCreated() && geometry.IsCreated() && opaque.IsCreated();

        static RenderTexture Target(string label, RenderTextureFormat format, int depth = 0)
        {
            var rt = new RenderTexture(Size, Size, depth, format, RenderTextureReadWrite.Linear)
            {
                name = "WhimShader " + label, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp
            };
            if (rt.Create()) return rt;
            Object.DestroyImmediate(rt);
            throw new InvalidOperationException("Could not allocate the fullscreen preview.");
        }

        internal static WhimFullscreenCapture Create(WhimFullscreenInput mode, Camera source)
        {
            if (mode == WhimFullscreenInput.SceneView) source = SceneView.lastActiveSceneView?.camera;
            if (mode != WhimFullscreenInput.Scene3D && source == null)
                throw new InvalidOperationException(mode == WhimFullscreenInput.SceneView ?
                    "Open a Scene view and refresh the preview." : "Select a scene camera to preview.");
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset)
                throw new InvalidOperationException("Fullscreen scene capture requires URP.");

            var frame = new WhimFullscreenCapture();
            var previous = RenderTexture.active;
            var stack = VolumeManager.instance.stack;
            bool srgb = GL.sRGBWrite, async = ShaderUtil.allowAsyncCompilation;
            var scene = EditorSceneManager.NewPreviewScene();
            var owned = new List<Object>();
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                var camera = Item(scene, "WhimShader snapshot", Vector3.zero).AddComponent<Camera>();
                camera.enabled = false;
                var data = camera.GetUniversalAdditionalCameraData();
                if (mode == WhimFullscreenInput.Scene3D)
                {
                    camera.scene = scene;
                    camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(scene);
                    Studio(scene, camera, owned);
                }
                else
                {
                    // Copy the view only. Never redirect a user's camera, run its scripts or change its renderer.
                    camera.CopyFrom(source);
                    camera.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
                    camera.scene = source.scene;
                    camera.overrideSceneCullingMask = source.overrideSceneCullingMask;
                    if (source.TryGetComponent<UniversalAdditionalCameraData>(out var settings))
                        data.SetRenderer(settings.rendererIndex);
                }
                camera.enabled = false;
                camera.cameraType = CameraType.Game;
                camera.targetTexture = null;
                camera.rect = new Rect(0, 0, 1, 1);
                camera.aspect = 1;
                camera.allowMSAA = camera.allowDynamicResolution = camera.useOcclusionCulling = false;
                data.renderPostProcessing = data.allowXRRendering = false;
                data.volumeLayerMask = 0;
                frame.clip = new Vector4(camera.nearClipPlane, camera.farClipPlane, camera.orthographic ? 1 : 0, 1);
                frame.color = Target("Color", RenderTextureFormat.ARGBHalf, 24);
                frame.geometry = Target("Normals + Depth", RenderTextureFormat.ARGBFloat);
                frame.opaque = Target("Opaque", RenderTextureFormat.ARGBHalf);

                var shader = AssetDatabase.LoadAssetAtPath<Shader>(WhimShaderWindow.PackagePath + "/Editor/URP/WhimFullscreenCapture.shader");
                if (shader == null || !shader.isSupported || ShaderUtil.ShaderHasError(shader))
                    throw new InvalidOperationException("Fullscreen capture shader is unavailable.");
                var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                owned.Add(material);
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = frame.color };
                if (!RenderPipeline.SupportsRenderRequest(camera, request))
                    throw new InvalidOperationException("Renderer does not support URP camera requests.");
                using var capture = new CapturePass(frame, material);
                void Enqueue(ScriptableRenderContext _, Camera current)
                {
                    if (current == camera) data.scriptableRenderer.EnqueuePass(capture);
                }
                RenderPipelineManager.beginCameraRendering += Enqueue;
                try { RenderPipeline.SubmitRenderRequest(camera, request); }
                finally { RenderPipelineManager.beginCameraRendering -= Enqueue; }
                if (!capture.completed || ShaderUtil.ShaderHasError(shader))
                    throw new InvalidOperationException("Renderer did not supply color, depth and normals.");
                return frame;
            }
            catch { frame.Dispose(); throw; }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = srgb;
                VolumeManager.instance.stack = stack;
                ShaderUtil.allowAsyncCompilation = async;
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                foreach (var item in owned) Object.DestroyImmediate(item);
            }
        }

        sealed class CapturePass : ScriptableRenderPass, IDisposable
        {
            readonly RTHandle geometry, opaque;
            readonly Material material;
            internal bool completed;

            internal CapturePass(WhimFullscreenCapture frame, Material material)
            {
                this.material = material;
                geometry = RTHandles.Alloc(frame.geometry);
                opaque = RTHandles.Alloc(frame.opaque);
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Color);
            }

            sealed class Inputs
            {
                internal TextureHandle depth, normal, opaque;
                internal CapturePass pass;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer context)
            {
                var resources = context.Get<UniversalResourceData>();
                if (!resources.cameraDepthTexture.IsValid() || !resources.cameraNormalsTexture.IsValid() ||
                    !resources.cameraOpaqueTexture.IsValid()) return;
                using var builder = graph.AddRasterRenderPass<Inputs>("WhimShader snapshot", out var inputs);
                inputs.pass = this;
                inputs.depth = resources.cameraDepthTexture;
                inputs.normal = resources.cameraNormalsTexture;
                inputs.opaque = resources.cameraOpaqueTexture;
                builder.UseTexture(inputs.depth);
                builder.UseTexture(inputs.normal);
                builder.UseTexture(inputs.opaque);
                builder.SetRenderAttachment(graph.ImportTexture(geometry), 0, AccessFlags.Write);
                builder.SetRenderAttachment(graph.ImportTexture(opaque), 1, AccessFlags.Write);
                builder.SetRenderFunc(static (Inputs data, RasterGraphContext ctx) =>
                {
                    var block = new MaterialPropertyBlock();
                    block.SetVector("_WhimExtent", new Vector4(Size, Size, 1f / Size, 1f / Size));
                    block.SetTexture("_SourceDepth", data.depth);
                    block.SetTexture("_SourceNormal", data.normal);
                    block.SetTexture("_SourceOpaque", data.opaque);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, data.pass.material, 0, MeshTopology.Triangles, 3, 1, block);
                    data.pass.completed = true;
                });
            }

            public void Dispose()
            {
                geometry.Release();
                opaque.Release();
            }
        }

        static GameObject Item(Scene scene, string name, Vector3 position)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.position = position;
            return go;
        }

        static void Studio(Scene scene, Camera camera, List<Object> owned)
        {
            camera.transform.position = new Vector3(3.25f, 3.15f, -6.5f);
            camera.transform.LookAt(new Vector3(0, 1.18f, 0));
            camera.fieldOfView = 34;
            camera.nearClipPlane = .15f;
            camera.farClipPlane = 13;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.045f, .09f, .18f);
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            var sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
            var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var cylinder = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");
            var ring = Torus();
            owned.Add(ring);
            void Shape(Mesh mesh, Vector3 at, Vector3 scale, Vector3 rotation, string hex, float smoothness = .35f)
            {
                if (!mesh || !shader) throw new InvalidOperationException("Missing built-in scene mesh or URP Lit.");
                var go = Item(scene, mesh.name, at);
                go.transform.rotation = Quaternion.Euler(rotation);
                var size = mesh.bounds.size;
                go.transform.localScale = mesh == ring ? scale : new Vector3(scale.x / size.x, scale.y / size.y, scale.z / size.z);
                var mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                owned.Add(mat);
                ColorUtility.TryParseHtmlString("#" + hex, out var tint);
                mat.SetColor("_BaseColor", tint);
                mat.SetColor("_EmissionColor", tint.linear * .16f);
                mat.EnableKeyword("_EMISSION");
                mat.SetFloat("_Smoothness", smoothness);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            }
            void LightAt(Vector3 direction, Color color, float power, bool shadow)
            {
                var light = Item(scene, "Studio", Vector3.zero).AddComponent<Light>();
                light.type = LightType.Directional;
                light.color = color;
                light.intensity = power;
                light.transform.rotation = Quaternion.LookRotation(direction);
                if (shadow) light.shadows = LightShadows.Soft;
            }
            LightAt(new Vector3(.6f, -.95f, .32f), new Color(1, .91f, .81f), 2.5f, true);
            LightAt(new Vector3(-.55f, -.3f, -.8f), new Color(.53f, .79f, 1), 1.35f, false);
            Shape(cube, new(0, -.12f, 0), new(18, .24f, 12), default, "637997", .12f);
            Shape(cylinder, new(-.92f, .35f, -.1f), new(2.05f, .7f, 2.05f), default, "C6D5E2");
            Shape(sphere, new(-.92f, 1.58f, -.1f), Vector3.one * 1.76f, default, "FF672F", .67f);
            Shape(cube, new(.68f, .54f, 1.09f), new(1.32f, 1.08f, 1.25f), new(0, -9, 0), "294898");
            Shape(ring, new(.68f, 1.87f, 1.09f), Vector3.one, new(-12, -6, 10), "39D9CD", .5f);
            Shape(cube, new(1.06f, .48f, -.52f), Vector3.one * .96f, new(0, 8, 0), "FFB12F");
            Shape(sphere, new(.08f, .36f, -1.34f), Vector3.one * .72f, default, "71DBED", .62f);
        }

        static Mesh Torus()
        {
            const int around = 72, tube = 24;
            var positions = new Vector3[around * tube];
            var normals = new Vector3[positions.Length];
            var triangles = new int[positions.Length * 6];
            for (int i = 0; i < around; ++i)
            for (int j = 0; j < tube; ++j)
            {
                float u = i * (Mathf.PI * 2 / around), v = j * (Mathf.PI * 2 / tube);
                int a = i * tube + j, b = ((i + 1) % around) * tube + j;
                int c = a - j + (j + 1) % tube, d = b - j + (j + 1) % tube;
                var radial = new Vector3(Mathf.Cos(u), Mathf.Sin(u), 0);
                normals[a] = radial * Mathf.Cos(v) + Vector3.forward * Mathf.Sin(v);
                positions[a] = radial * .60f + normals[a] * .20f;
                int t = a * 6;
                triangles[t] = a; triangles[t + 1] = b; triangles[t + 2] = c;
                triangles[t + 3] = c; triangles[t + 4] = b; triangles[t + 5] = d;
            }
            return new Mesh { name = "Torus", hideFlags = HideFlags.HideAndDontSave,
                vertices = positions, normals = normals, triangles = triangles };
        }

        public void Dispose()
        {
            Object.DestroyImmediate(color);
            Object.DestroyImmediate(geometry);
            Object.DestroyImmediate(opaque);
            color = geometry = opaque = null;
        }
    }
}
