using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.SceneManagement;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckCustomPassUI(string monitor) =>
            CheckGraphView(monitor, "Custom Passes", host => host.CheckPassFields(monitor));

        async Task<object> CheckPassFields(string monitor)
        {
            layout.treeNodes.Single(n => n.tabs.Contains(ShaderGraphPanelKind.ShaderSettings)).selected =
                ShaderGraphPanelKind.ShaderSettings;
            CreateGUI();
            await Task.Delay(160);
            validationGuard.Check();
            var panel = settingsPanel.Q<WhimCustomPassSettings>();
            panel.AddPass(null);
            var name = panel.Q<TextField>("pass-name");
            var mode = panel.Q<TextField>("pass-light-mode");
            name.value = "Outline";
            mode.value = "ShadowCaster";
            bool rejected = mode.value != "ShadowCaster";
            mode.value = "WhimOutline";
            var pass = WhimCustomPass.Target(Graph).customPasses.Single();
            panel.Q<EnumField>().value = WhimCustomPass.Faces.Back;
            Repaint();
            await Task.Delay(360);
            validationGuard.Check();
            if (!rejected || pass.name != "Outline" || pass.lightMode != "WhimOutline" || pass.faces != WhimCustomPass.Faces.Back)
                throw new InvalidOperationException("Custom pass controls did not update the target correctly.");
            var path = Directory.CreateDirectory(Path.GetFullPath("Temp/WhimShader/Previews"));
            string imagePath = Path.Combine(path.FullName, $"custom-passes-{monitor}.png");
            var scroll = panel.GetFirstAncestorOfType<ScrollView>();
            CaptureRoutingNode(scroll.contentViewport, imagePath);
            var field = mode.worldBound;
            var dock = scroll.contentViewport.worldBound;
            if (field.width < 80 || field.xMax > dock.xMax + 1 || field.xMin < dock.xMin ||
                field.yMax > dock.yMax + 1 || name.worldBound.yMin < dock.yMin - 1)
                throw new InvalidOperationException($"Light Mode field {field} clipped at {dock}, offset {scroll.scrollOffset}. {imagePath}");
            return new { passed = true, dock = dock.ToString(), field = field.ToString(), imagePath };
        }
    }

    public static partial class WhimShaderURPValidation
    {
        const string OutlineMode = "WhimOutline";

        public static object Outline(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            if (running || GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline)
                throw new InvalidOperationException("An idle URP renderer is required.");
            const int size = 416;
            var previous = RenderTexture.active;
            var previousStack = VolumeManager.instance.stack;
            bool async = ShaderUtil.allowAsyncCompilation, srgb = GL.sRGBWrite;
            var scene = EditorSceneManager.NewPreviewScene();
            RenderTexture frame = null;
            Texture2D pixels = null;
            Mesh mesh = null;
            RenderObjects feature = null;
            running = true;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                using var fixture = new Fixture("Outline", OutlineGraph);
                int index = fixture.material.FindPass("Outline");
                if (index < 0 || fixture.shader.FindPassTagValue(index, new ShaderTagId("LightMode")).name != OutlineMode)
                    throw new InvalidOperationException("Missing WhimOutline pass.");
                CompilePass(fixture.material, index, "Outline");
                guard.Check();
                var camera = TestCamera(scene, 1);
                camera.orthographicSize = 1.8f;
                var data = camera.GetUniversalAdditionalCameraData();
                data.renderShadows = false;
                var sun = TestObject(scene, "Key", Vector3.zero).AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.transform.rotation = Quaternion.LookRotation(new Vector3(.55f, -.75f, 1));
                sun.intensity = 1.55f;
                var shape = TestObject(scene, "Outline subject", Vector3.zero);
                mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                BuildKnot(mesh);
                shape.AddComponent<MeshFilter>().sharedMesh = mesh;
                shape.AddComponent<MeshRenderer>().sharedMaterial = fixture.material;

                feature = ScriptableObject.CreateInstance<RenderObjects>();
                feature.hideFlags = HideFlags.HideAndDontSave;
                feature.settings.Event = RenderPassEvent.AfterRenderingOpaques;
                feature.settings.overrideMode = RenderObjects.RenderObjectsSettings.OverrideMaterialMode.None;
                feature.settings.filterSettings.LayerMask = 1 << shape.layer;
                feature.settings.filterSettings.PassNames = new[] { OutlineMode };
                feature.Create();
                frame = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                pixels = new Texture2D(size * 2, size, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = frame };
                if (!RenderPipeline.SupportsRenderRequest(camera, request))
                    throw new InvalidOperationException("A URP camera request is required.");
                int injections = 0;
                Draw(0);
                RenderPipelineManager.beginCameraRendering += Enqueue;
                try { Draw(size); }
                finally { RenderPipelineManager.beginCameraRendering -= Enqueue; }
                pixels.Apply(false, false);
                AssertShader(fixture.shader, "Render Objects Outline");
                var directory = Directory.CreateDirectory(Path.GetFullPath("Temp/WhimShader/Previews"));
                string imagePath = Path.Combine(directory.FullName, $"outline-{monitor}.png");
                File.WriteAllBytes(imagePath, pixels.EncodeToPNG());
                var samples = pixels.GetPixels32();
                int before = 0, after = 0, unchangedSurface = 0;
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int at = y * size * 2 + x;
                    var a = samples[at];
                    var b = samples[at + size];
                    if (Orange(a)) before++;
                    if (Orange(b)) after++;
                    if (a.b > 125 && a.b > a.r + 45 && Math.Abs(a.b - b.b) < 4) unchangedSurface++;
                }
                if (injections != 1 || before != 0 || after < size || after > size * size / 4 || unchangedSurface < 2000)
                    throw new Exception($"Outline failed: injections={injections}, orange={before}/{after}, unchanged={unchangedSurface}. {imagePath}");
                return new { passed = true, imagePath, pipeline = pipeline.name, index, injections, before, after, unchangedSurface };

                static bool Orange(Color32 c) => c.r > 215 && c.g > 30 && c.b < 90;
                void Draw(int x)
                {
                    guard.Check();
                    RenderPipeline.SubmitRenderRequest(camera, request);
                    guard.Check();
                    RenderTexture.active = frame;
                    pixels.ReadPixels(new Rect(0, 0, size, size), x, 0, false);
                    RenderTexture.active = previous;
                }
                void Enqueue(ScriptableRenderContext context, Camera current)
                {
                    if (current != camera) return;
                    // Give the real feature only the camera metadata needed by its
                    // admission check. URP supplies live culling, lights and targets
                    // when the queued RenderObjectsPass records its render graph.
                    using var frameData = new ContextContainer();
                    var cameraData = frameData.Create<UniversalCameraData>();
                    cameraData.camera = current;
                    cameraData.cameraType = current.cameraType;
                    cameraData.targetTexture = current.targetTexture;
                    var rendering = new RenderingData(frameData);
                    feature.AddRenderPasses(data.scriptableRenderer, ref rendering);
                    injections++;
                }
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = srgb;
                VolumeManager.instance.stack = previousStack;
                ShaderUtil.allowAsyncCompilation = async;
                running = false;
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                if (feature != null) { feature.Dispose(); Object.DestroyImmediate(feature); }
                if (frame != null) RenderTexture.ReleaseTemporary(frame);
                if (pixels != null) Object.DestroyImmediate(pixels);
                if (mesh != null) Object.DestroyImmediate(mesh);
            }
        }

        // A closed trefoil exercises the outline at concave edges and self-occlusion.
        static void BuildKnot(Mesh mesh)
        {
            const int rings = 192, sides = 28;
            var vertices = new Vector3[rings * sides];
            var normals = new Vector3[vertices.Length];
            var triangles = new int[vertices.Length * 6];
            static Vector3 Center(float t) => new Vector3(
                .45f * (Mathf.Sin(t) + 2 * Mathf.Sin(2 * t)),
                .45f * (Mathf.Cos(t) - 2 * Mathf.Cos(2 * t) + .47f),
                -.52f * Mathf.Sin(3 * t));
            for (int i = 0; i < rings; i++)
            {
                float t = i * 2 * Mathf.PI / rings;
                var tangent = (Center(t + .001f) - Center(t - .001f)).normalized;
                var axis = Vector3.Cross(tangent, Vector3.forward).normalized;
                var second = Vector3.Cross(tangent, axis);
                for (int j = 0; j < sides; j++)
                {
                    float angle = j * 2 * Mathf.PI / sides;
                    int a = i * sides + j, b = i * sides + (j + 1) % sides;
                    int c = (a + sides) % vertices.Length, d = (b + sides) % vertices.Length;
                    normals[a] = Mathf.Cos(angle) * axis + Mathf.Sin(angle) * second;
                    vertices[a] = Center(t) + normals[a] * .235f;
                    int k = a * 6;
                    triangles[k] = a; triangles[k + 1] = b; triangles[k + 2] = c;
                    triangles[k + 3] = b; triangles[k + 4] = d; triangles[k + 5] = c;
                }
            }
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.triangles = triangles;
        }

        static void OutlineGraph(GraphData graph)
        {
            var pass = WhimCustomPass.Add(WhimCustomPass.Target(graph).customPasses);
            pass.name = "Outline";
            pass.lightMode = OutlineMode;
            pass.faces = WhimCustomPass.Faces.Back;

            var pbr = graph.GetNodes<UnityPBRNode>().Single();
            pbr.FindInputSlot<Vector3MaterialSlot>(UnityPBRNode.BaseColorSlot).value = new Vector3(.025f, .38f, .67f);
            pbr.FindInputSlot<Vector3MaterialSlot>(UnityPBRNode.EmissionSlot).value = new Vector3(.004f, .026f, .07f);
            var pos = new PositionNode();
            var normal = new NormalVectorNode();
            foreach (var node in new GeometryNode[] { pos, normal })
            {
                var space = node.spacePopup;
                space.selectedEntry = (int)CoordinateSpace.Object;
                node.spacePopup = space;
                graph.AddNode(node);
            }

            var width = new Vector1Node();
            width.FindInputSlot<Vector1MaterialSlot>(Vector1Node.InputSlotXId).value = .055f;
            var orange = new Vector3Node();
            orange.FindInputSlot<Vector1MaterialSlot>(Vector3Node.InputSlotXId).value = 1;
            orange.FindInputSlot<Vector1MaterialSlot>(Vector3Node.InputSlotYId).value = .24f;
            orange.FindInputSlot<Vector1MaterialSlot>(Vector3Node.InputSlotZId).value = .025f;
            var scale = new MultiplyNode();
            var expand = new AddNode();
            graph.AddNode(width);
            graph.AddNode(orange);
            graph.AddNode(scale);
            graph.AddNode(expand);
            Wire(normal, 0, scale, 0);
            Wire(width, Vector1Node.OutputSlotId, scale, 1);
            Wire(pos, 0, expand, 0);
            Wire(scale, 2, expand, 1);
            Wire(pos, 0, Block(graph, BlockFields.VertexDescription.Position), 0);
            Override(BlockFields.VertexDescription.Position, expand, 2);
            Override(WhimSurfaceBlocks.Color, orange, Vector3Node.OutputSlotId);

            void Wire(AbstractMaterialNode from, int output, AbstractMaterialNode to, int input)
            {
                if (graph.Connect(from.GetSlotReference(output), to.GetSlotReference(input)) == null)
                    throw new InvalidOperationException($"Outline connection failed: {from.name} to {to.name}.");
            }
            void Override(BlockFieldDescriptor descriptor, AbstractMaterialNode source, int output)
            {
                var slot = Block(graph, descriptor).FindInputSlot<MaterialSlot>(0);
                var menu = new DropdownMenu();
                WhimShaderPassSwitchNode node = null;
                WhimShaderWindow.InsertPassActions(menu, key => node = WhimShaderWindow.InsertPassSwitch(
                    graph, slot, key, Vector2.zero), graph);
                menu.MenuItems().OfType<DropdownMenuAction>().Single(a => a.name == "Insert Pass Switch/Outline").Execute();
                if (node == null) throw new InvalidOperationException("Outline switch insertion failed.");
                Wire(source, output, node, node.For(pass).id);
            }
        }

        public static object CustomPasses(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            var graph = WhimShaderURP.CreateGraph();
            var owner = graph.owner;
            try
            {
                OutlineGraph(graph);
                var passes = WhimCustomPass.Target(graph).customPasses;
                var first = passes.Single();
                var original = first.id;
                var duplicate = WhimCustomPass.Add(passes, first);
                if (duplicate.id == original || duplicate.lightMode == first.lightMode || duplicate.name == first.name ||
                    WhimCustomPass.Error(passes, first, "shadowcaster", true) == null ||
                    WhimCustomPass.Error(passes, first, duplicate.lightMode, true) == null ||
                    WhimCustomPass.Error(passes, first, "oops\"}", false) == null)
                    throw new Exception("Custom pass identities or validation failed.");
                duplicate.colorMask = WhimCustomPass.Channels.R | WhimCustomPass.Channels.B;
                duplicate.stencil = true;
                duplicate.reference = 37;
                duplicate.pass = StencilOp.Replace;
                duplicate.blend = WhimCustomPass.Blending.Alpha;
                duplicate.zTest = WhimCustomPass.Comparison.GEqual;
                duplicate.zWrite = WhimCustomPass.WriteDepth.On;
                var settings = WhimShaderURP.BuildSettings(graph, () => { });
                if (settings.Q<Button>("add-custom-pass") == null ||
                    settings.Query<TextField>("pass-light-mode").ToList().Count != 2)
                    throw new Exception("Custom pass controls are missing from Shader Settings.");

                var sw = (WhimShaderPassSwitchNode)Block(graph, WhimSurfaceBlocks.Color).GetInputNodeFromSlot(0);
                var row = sw.For(first);
                int port = row.id;
                sw.Toggle(row, duplicate);
                sw.Toggle(row, 2);
                first.name = "Renamed";
                first.lightMode = "RenamedTag";
                foreach (var n in graph.GetNodes<WhimShaderPassSwitchNode>()) n.RefreshLabels();
                if (sw.Selected(first) != port || sw.Selected(duplicate) != port || sw.Selected(2) != port ||
                    !sw.FindInputSlot<MaterialSlot>(port).displayName.Contains(first.name))
                    throw new Exception("Renaming or grouping lost a custom override.");
                graph.ValidateGraph();
                var saved = MultiJson.Serialize(graph);
                guard.Check();
                WhimCustomPass.Remove(graph, first);
                var vertex = (WhimShaderPassSwitchNode)Block(graph, BlockFields.VertexDescription.Position).GetInputNodeFromSlot(0);
                if (vertex.Rows.Count != 0 || sw.Selected(duplicate) != port || sw.GetInputNodeFromSlot(port) is not Vector3Node)
                    throw new Exception("Deleting a pass damaged an unrelated connection.");
                var deleted = MultiJson.Serialize(graph);
                Restore(saved);
                Restore(deleted);
                if (WhimCustomPass.Target(graph).customPasses.Count != 1) throw new Exception("Redo did not delete the pass.");
                Restore(saved);
                var restored = WhimCustomPass.Target(graph).customPasses.Single(p => p.id == original);
                var restoredNode = (WhimShaderPassSwitchNode)Block(graph, WhimSurfaceBlocks.Color).GetInputNodeFromSlot(0);
                if (restored.name != "Renamed" || restored.lightMode != "RenamedTag" || restoredNode.Selected(restored) != port ||
                    restoredNode.GetInputNodeFromSlot(port) is not Vector3Node)
                    throw new Exception("Pass settings or ports were lost on restore.");
                guard.Check();

                string source = WhimShaderSwitcherNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "Hidden/WhimShader/CustomPasses", true).generatedShader;
                var a = Section("Renamed");
                var b = Section(duplicate.name);
                if (!a.Contains("RenamedTag") || !a.Contains("Cull Front") || !a.Contains("ZWrite Off") ||
                    !a.Contains("ZTest LEqual") || !a.Contains("Unity_Multiply_") || b.Contains("Unity_Multiply_") ||
                    !b.Contains("ColorMask RB") || !b.Contains("ZWrite On") || !b.Contains("ZTest GEqual") ||
                    !b.Contains("Blend SrcAlpha OneMinusSrcAlpha") || !b.Contains("Ref 37") || !b.Contains("Pass Replace"))
                    throw new Exception("Per-pass state or branch isolation failed.");
                guard.Check();
                var shader = ShaderUtil.CreateShaderAsset(source, false);
                Material mat = null;
                try
                {
                    shader.hideFlags = HideFlags.HideAndDontSave;
                    AssertShader(shader, "Custom passes");
                    mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    foreach (var p in WhimCustomPass.Target(graph).customPasses)
                    {
                        guard.Check();
                        int i = mat.FindPass(p.name);
                        if (i < 0 || shader.FindPassTagValue(i, new ShaderTagId("LightMode")).name != p.lightMode)
                            throw new Exception("Missing material pass: " + p.name);
                        CompilePass(mat, i, p.name);
                    }
                    return new { passed = true, materialPasses = mat.passCount, restoredPort = port, tag = restored.lightMode };
                }
                finally
                {
                    if (mat != null) Object.DestroyImmediate(mat);
                    if (shader != null) Object.DestroyImmediate(shader);
                }

                string Section(string name)
                {
                    int start = source.IndexOf("Name \"" + name + "\"", StringComparison.Ordinal);
                    if (start < 0) throw new Exception("Missing custom pass: " + name);
                    return source.Substring(start, source.IndexOf("ENDHLSL", start, StringComparison.Ordinal) - start);
                }
                void Restore(string json)
                {
                    graph.ClearChanges();
                    var snapshot = new GraphData();
                    MultiJson.Deserialize(snapshot, json);
                    owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = snapshot });
                    graph.ValidateGraph();
                }
            }
            finally { Object.DestroyImmediate(owner); }
        }
    }
}
